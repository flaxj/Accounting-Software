using AccountingSoftware.Audit;
using AccountingSoftware.Business;
using AccountingSoftware.Core;
using AccountingSoftware.Reconciliation;
using AccountingSoftware.Scheduling;
using AccountingSoftware.Web.Shared.Services;

namespace AccountingSoftware.Web.Tests;

/// <summary>The demo company: sound books apart from the eight documented, seeded audit defects.</summary>
public sealed class DemoDataTests : IClassFixture<DemoDataTests.DemoFixture>
{
    public sealed class DemoFixture
    {
        public const int Year = 2025;
        public Book Book { get; } = DemoData.Build(Year);
    }

    private const int FY = DemoFixture.Year;
    private readonly Book _book;
    private readonly IReadOnlyDictionary<string, Guid> _defects;

    public DemoDataTests(DemoFixture fixture)
    {
        _book = fixture.Book;
        _defects = DemoData.DefectsOf(_book);
    }

    private Account Acc(string path) => _book.FindAccountByFullName(path) ?? throw new InvalidOperationException(path);
    private Account Checking => Acc("Assets:Current Assets:Checking Account");

    [Fact]
    public void Book_balances()
    {
        // the sum of all account balances in the book currency is zero (the stock account is valued at cost through its splits' values)
        var total = _book.Splits.Aggregate(Rational.Zero, (sum, s) => sum + s.Value);
        Assert.True(total.IsZero, $"Trial balance is off by {total}");

        // assets = liabilities + equity + (income - expenses) per fundamental type
        var byType = _book.Transactions.SelectMany(t => t.Splits).GroupBy(s => AccountTypeRules.Fundamental(s.Account!.Type))
            .ToDictionary(g => g.Key, g => g.Aggregate(Rational.Zero, (sum, s) => sum + s.Value));
        Assert.True(byType[AccountType.Asset].IsPositive);
        Assert.True((byType.Values.Aggregate(Rational.Zero, (a, b) => a + b)).IsZero);
    }

    [Fact]
    public void Every_transaction_is_balanced()
    {
        Assert.True(_book.Transactions.Count > 600, $"Only {_book.Transactions.Count} transactions");
        var unbalanced = _book.Transactions.Where(t => !t.IsBalanced).Select(t => t.ToString()).ToList();
        Assert.True(unbalanced.Count == 0, "Unbalanced: " + string.Join("; ", unbalanced));
        Assert.All(_book.Transactions, t => Assert.True(t.Splits.Count >= 2));
        Assert.All(_book.Transactions, t => Assert.False(string.IsNullOrWhiteSpace(t.EnteredBy)));
    }

    [Fact]
    public void Scrub_is_clean()
    {
        var report = Scrubber.Run(_book, dryRun: true);
        var problems = report.Findings.Where(f => f.Severity != ScrubSeverity.Info).Select(f => $"{f.Kind}: {f.Message}").ToList();
        Assert.True(report.IsClean, "Scrub findings: " + string.Join("; ", problems.Take(10)));
        Assert.Null(_book.FindAccountByFullName("Imbalance-USD"));
        Assert.Null(_book.FindAccountByFullName("Orphan-USD"));
    }

    [Fact]
    public void Covers_two_years_and_every_module()
    {
        Assert.True(DemoData.IsDemo(_book));
        Assert.Equal(FY, DemoData.FiscalYearOf(_book));
        var dates = _book.Transactions.Select(t => t.PostedDate).ToList();
        Assert.Equal(new DateOnly(FY - 1, 1, 1), dates.Min());
        Assert.True(dates.Max() > new DateOnly(FY, 12, 31));
        for (int m = 1; m <= 12; m++)
        {
            Assert.Contains(dates, d => d.Year == FY && d.Month == m);
            Assert.Contains(dates, d => d.Year == FY - 1 && d.Month == m);
        }

        // Business
        var biz = _book.Business();
        Assert.Equal(DemoData.CompanyName, biz.Options.CompanyName);
        Assert.Equal(4, biz.Customers.Count());
        Assert.Equal(5, biz.Vendors.Count());
        Assert.True(biz.Invoices.Count(i => i.IsPosted) > 150);
        Assert.NotEmpty(biz.GetDocumentsDue(receivables: true, daysInAdvance: 0));      // January invoices still unpaid

        // Scheduling: scheduled rent and a budget
        Assert.Equal(2, _book.Collection<ScheduledTransaction>().Count());
        Assert.Equal(26, Acc("Expenses:Rent").Splits.Count);      // 24 months and the first two of the following year
        Assert.Single(_book.Collection<Budget>());

        // Investments: shares held, with prices
        var stock = Acc("Assets:Investments:Brokerage Account:Stock:ACME");
        Assert.Equal((Rational)220, stock.Balance);
        Assert.True(_book.Prices.GetPrices(stock.Commodity!).Count >= 24);

        // fixed assets and depreciation
        Assert.True(Acc("Assets:Fixed Assets:Accumulated Depreciation").Balance.IsNegative);
        Assert.Equal((Rational)18480, Acc("Assets:Fixed Assets:Office Equipment").Balance);

        // Reconciliation: prior year closed and locked, accounts reconciled
        Assert.Equal(new DateOnly(FY - 1, 12, 31), PeriodLock.GetLockDate(_book));
        Assert.Contains(_book.Transactions, t => t.IsClosing && t.PostedDate == new DateOnly(FY - 1, 12, 31));
        Assert.True(Checking.Splits.Count(s => s.ReconcileState == ReconcileState.Reconciled) > 200);

        // ImportExport: statement lines carry their online id
        Assert.Equal(24, Checking.Splits.Count(s => !string.IsNullOrEmpty(s.OnlineId)));

        // users and segregation of duties
        var users = _book.Transactions.Select(t => t.EnteredBy).Distinct().ToList();
        Assert.Contains("clerk", users);
        Assert.Contains("cashier", users);
        Assert.Contains("controller", users);
        Assert.Equal(7, UserDirectory.Read(_book).Count);
        Assert.Equal(DemoData.PriceList.Count, _book.Slots.Get<List<DemoData.DemoPrice>>(DemoData.PriceListSlot)!.Count);
    }

    [Fact]
    public void Seeded_defects_are_present_and_nothing_else_of_their_kind()
    {
        Assert.Equal(DemoData.DefectNames.OrderBy(n => n), _defects.Keys.OrderBy(n => n));
        var inYear = _book.Transactions.Where(t => t.PostedDate.Year == FY && !t.IsClosing).ToList();
        Rational Size(Transaction t) => t.Splits.Where(s => s.Value.IsPositive).Aggregate(Rational.Zero, (a, s) => a + s.Value);

        // 1 + 2: authorization. The only large entries not properly approved are the two seeded ones.
        var unapproved = inYear.Where(t => Size(t) >= 1000 && t.ApprovedBy is null).ToList();
        Assert.Equal(_defects["unapprovedPayment"], Assert.Single(unapproved).Id);
        Assert.Equal((Rational)18750, Size(unapproved[0]));
        var selfApproved = _book.Transactions.Where(t => t.ApprovedBy is not null && t.ApprovedBy == t.EnteredBy).ToList();
        Assert.Equal(_defects["selfApproved"], Assert.Single(selfApproved).Id);

        // 3: the checking account is reconciled to the end of November only
        Assert.Equal(Checking.Id, _defects["unreconciledFinalMonth"]);
        var reconciled = Checking.Splits.Where(s => s.ReconcileState == ReconcileState.Reconciled).Max(s => s.Transaction.PostedDate);
        Assert.True(reconciled <= new DateOnly(FY, 11, 30) && reconciled.Month == 11, $"Checking reconciled to {reconciled}");
        Assert.Contains(Checking.Splits, s => s.Transaction.PostedDate.Year == FY && s.Transaction.PostedDate.Month == 12 && s.ReconcileState != ReconcileState.Reconciled);
        var card = Acc("Liabilities:Credit Card");
        Assert.DoesNotContain(card.Splits, s => s.Transaction.PostedDate <= new DateOnly(FY, 12, 31) && s.ReconcileState != ReconcileState.Reconciled);

        // 4: one invoice line is priced off the price list
        var biz = _book.Business();
        var prices = DemoData.PriceList.ToDictionary(p => p.Item, p => (Rational)p.UnitPrice);
        var offPrice = biz.Invoices.Where(i => i.IsPosted && i.Owner?.Type == OwnerType.Customer)
            .Where(i => i.Entries.Any(e => prices.TryGetValue(e.Description, out var list) && e.Price != list)).ToList();
        Assert.Equal(_defects["offPriceInvoice"], Assert.Single(offPrice).Id);

        // 5: one vendor payment is duplicated (same day, same amount, same payee)
        var duplicates = Checking.Splits.Where(s => s.Value.IsNegative && s.Transaction.PostedDate.Year == FY)
            .GroupBy(s => (s.Transaction.PostedDate, s.Value, s.Transaction.Description)).Where(g => g.Count() > 1).ToList();
        var pair = Assert.Single(duplicates);
        Assert.Contains(pair, s => s.Transaction.Id == _defects["duplicatePayment"]);

        // 6: exactly one number is missing from the customer invoice sequence
        var numbers = biz.Invoices.Where(i => i.Owner?.Type == OwnerType.Customer && int.TryParse(i.Number, out _)).Select(i => int.Parse(i.Number)).OrderBy(n => n).ToList();
        var missing = Enumerable.Range(numbers[0], numbers[^1] - numbers[0] + 1).Except(numbers).ToList();
        Assert.Single(missing);
        Assert.DoesNotContain(biz.Invoices, i => i.Id == _defects["invoiceNumberGap"]);

        // 7: one invoice dated after the year end is posted before it
        var cutoff = biz.Invoices.Where(i => i.IsPosted && i.DateOpened is { } opened && opened.Year == FY + 1 && biz.GetPostedTransaction(i)!.PostedDate.Year == FY).ToList();
        Assert.Equal(_defects["cutoffInvoice"], Assert.Single(cutoff).Id);

        // 8: the round-amount period-end journal entry without a supporting document
        var round = _book.FindTransaction(_defects["roundPeriodEndEntry"])!;
        Assert.Equal(new DateOnly(FY, 12, 31), round.PostedDate);
        Assert.Equal((Rational)25000, Size(round));
        Assert.Empty(round.DocumentReferences);
    }

    [Fact]
    public void Audit_engines_find_the_seeded_defects()
    {
        // run on a copy so the fixture book stays as built
        var book = BookSerializer.Deserialize(BookSerializer.Serialize(_book));
        const string Senior = "auditor", Partner = "partner";
        var audit = book.Audit();
        void As(string user, Action work) => book.Execute(user, _ => work());
        void Sign(AuditEngagement x, AuditStepId step, string? conclusion = null)
        {
            if (conclusion is not null) As(Senior, () => audit.SetConclusion(x, step, conclusion));
            var issues = audit.GetCompletionIssues(x, step);
            Assert.True(issues.Count == 0, $"{step} cannot be completed: {string.Join(" | ", issues)}");
            As(Senior, () => audit.CompleteStep(x, step, conclusion));
            As(Partner, () => audit.ReviewStep(x, step));
        }

        // Phase I, as short as the engine allows
        var e = book.Execute(Partner, _ =>
        {
            var x = audit.CreateEngagement(DemoData.CompanyName, new DateOnly(FY, 1, 1), new DateOnly(FY, 12, 31));
            audit.AddTeamMember(x, Senior, TeamRole.Senior, "Sam Senior");
            audit.UpdateSettings(x, s => s.AuthorizationThreshold = 1000);
            return x;
        });
        As(Senior, () =>
        {
            foreach (var q in e.Acceptance.Checklist.ToList()) audit.AnswerAcceptance(e, q.Key, ChecklistAnswer.Yes);
            audit.RecordEngagementLetter(e, new DateOnly(FY + 1, 1, 20), "EL-01");
        });
        As(Partner, () => { audit.DeclareIndependence(e); audit.AcceptClient(e); });
        Sign(e, AuditStepId.AcceptClientAndPerformInitialPlanning);
        As(Senior, () => { foreach (var a in Enum.GetValues<UnderstandingArea>()) audit.DocumentUnderstanding(e, a, $"Documented: {a}."); });
        Sign(e, AuditStepId.UnderstandClientBusinessAndIndustry);
        As(Senior, () => audit.AddBusinessRisk(e, new BusinessRisk
        {
            Description = "Dependence on four customers", Likelihood = Likelihood.Moderate, Impact = Likelihood.Moderate,
            AffectedAreas = { AccountArea.Revenue }, Assertions = { Assertion.Existence }, Response = "Extended revenue testing.",
        }));
        Sign(e, AuditStepId.AssessClientBusinessRisk, "Business risk is moderate.");
        As(Senior, () =>
        {
            audit.SetMateriality(e, MaterialityBenchmark.TotalRevenue);
            foreach (var r in e.RiskAssessments.Where(r => r.InScope).ToList()) audit.AssessInherentRisk(e, r.Area, RiskLevel.Moderate, "Routine transactions.");
        });
        Sign(e, AuditStepId.SetMaterialityAndAssessAcceptedAuditRiskAndInherentRisk);
        As(Senior, () =>
        {
            var c = audit.AddControl(e, new InternalControl
            {
                Area = AccountArea.None, Objective = "Only valid transactions are recorded",
                Description = "Manager approves transactions above 1,000", TestedBy = AuditTest.TransactionAuthorization,
            });
            audit.EvaluateControlDesign(e, c.Id, ControlDesignEvaluation.Effective);
            foreach (var r in e.RiskAssessments.Where(r => r.InScope).ToList()) audit.AssessControlRisk(e, r.Area, RiskLevel.Low);
        });
        Sign(e, AuditStepId.UnderstandInternalControlAndAssessControlRisk);
        As(Senior, () => audit.GeneratePlanAndProgram(e));
        Sign(e, AuditStepId.DevelopOverallAuditPlanAndAuditProgram);

        // Phase II: tests of controls and substantive tests of transactions over the whole population
        As(Senior, () =>
        {
            audit.LoadPriceList(e, DemoData.PriceList.Select(p => new ApprovedPrice { Item = p.Item, UnitPrice = p.UnitPrice }));
            audit.RunTestsOfControls(e);
            audit.RunSubstantiveTestsOfTransactions(e, TestOptions.All);
        });
        var findings = e.Findings.Where(f => f.Severity != FindingSeverity.Info).ToList();
        string all = string.Join("\n", findings.Select(f => $"{f.Test}/{f.Kind}: {f.Title} | {f.Detail}"));
        var d = DemoData.DefectsOf(book);

        Assert.Contains(findings, f => f.Test == AuditTest.TransactionAuthorization && f.TransactionId == d["unapprovedPayment"]);
        Assert.Contains(findings, f => f.Test == AuditTest.TransactionAuthorization && f.TransactionId == d["selfApproved"]);
        Assert.Contains(findings, f => f.Test == AuditTest.AccountReconciliations && f.AccountId == d["unreconciledFinalMonth"]);
        Assert.Contains(findings, f => f.Test == AuditTest.PricingAccuracy);
        Assert.Contains(findings, f => f.Test == AuditTest.DuplicateDetection);
        Assert.Contains(findings, f => f.Test == AuditTest.SequenceCompleteness);
        Assert.Contains(findings, f => f.Test == AuditTest.Cutoff);
        Assert.Contains(findings, f => f.TransactionId == d["roundPeriodEndEntry"]);
        Assert.True(findings.Count <= 12, $"{findings.Count} findings - the demo should be clean apart from the seeded defects:\n{all}");
    }
}
