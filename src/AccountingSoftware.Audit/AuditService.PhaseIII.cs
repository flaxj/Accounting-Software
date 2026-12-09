using AccountingSoftware.Business;
using AccountingSoftware.Core;

namespace AccountingSoftware.Audit;

// Phase III: analytical procedures and tests of details of balances.
public sealed partial class AuditService
{
    private const AuditStepId AnalyticsStep = AuditStepId.PerformAnalyticalProcedures;
    private const AuditStepId DetailsStep = AuditStepId.PerformTestsOfDetailsOfBalances;

    private Rational Trivial(AuditEngagement e) => e.Materiality?.ClearlyTrivialThreshold ?? Rational.Zero;

    private Rational NaturalBalance(Account a, DateOnly asOf, bool descendants = false) =>
        a.GetBalance(new BalanceQuery { AsOf = asOf, ReportCurrency = Book.DefaultCurrency, IncludeDescendants = descendants }) * FinancialData.NaturalSign(a.Type);

    private Rational AreaBalance(AuditEngagement e, AccountArea area, DateOnly asOf) =>
        Book.Accounts.Where(a => a.HasSplits && FinancialData.AreaOf(e, a) == area).Aggregate(Rational.Zero, (x, a) => x + NaturalBalance(a, asOf));

    // ------------------------------------------------------------------------------------------ analytical procedures

    /// <summary>
    /// Performs the substantive analytical procedures: comparison of the current with the prior period per account,
    /// comparison with the budget (when the Scheduling module has one covering the period), common-size analysis,
    /// ratio analysis and monthly trend outliers (a month is an outlier when it deviates from the median of the other
    /// months by more than the outlier factor times their median absolute deviation). Each line carries the expectation, the threshold and whether it is
    /// flagged; a flagged fluctuation must be explained (<see cref="ExplainFluctuation"/>) before the step can be
    /// completed. Running again keeps the explanations of lines that are still there.
    /// </summary>
    public IReadOnlyList<AnalyticalItem> RunAnalyticalProcedures(AuditEngagement e) =>
        Change(e, "analytics.run", "", AnalyticsStep, () =>
        {
            Open(e, AnalyticsStep);
            var items = new List<AnalyticalItem>();
            var current = FinancialData.Current(Book, e);
            var prior = FinancialData.Prior(Book, e);
            bool hasPrior = prior.Lines.Count > 0;
            var set = e.Settings;
            var floor = Trivial(e);
            string priorLabel = hasPrior ? $"prior period {Iso(e.PriorPeriodStart)}..{Iso(e.PriorPeriodEnd)}" : "no prior-period data";

            AnalyticalItem Line(AuditTest test, string key, string label, AccountArea area, Rational cur, Rational expected, string source, Rational threshold, bool flagged, Guid? account = null)
            {
                var item = new AnalyticalItem
                {
                    Test = test, Key = $"{test}/{key}", Label = label, Area = area, AccountId = account, Current = cur, Expectation = expected, ExpectationSource = source,
                    Difference = cur - expected, DifferencePercent = expected.IsZero ? null : ((cur - expected) / expected.Abs() * 100).Reduce(), Threshold = threshold, Flagged = flagged,
                };
                items.Add(item);
                return item;
            }
            bool Exceeds(Rational cur, Rational expected, Rational percent) =>
                (cur - expected).Abs() > floor && (expected.IsZero ? !cur.IsZero : ((cur - expected) / expected).Abs() * 100 > percent);

            // 1. current period against prior period, per account and for the main totals
            foreach (var id in current.Lines.Select(l => l.AccountId).Union(prior.Lines.Select(l => l.AccountId)).ToList())
            {
                var account = Book.FindAccount(id);
                if (account is null) continue;
                Rational cur = current.Of(id), exp = prior.Of(id);
                Line(AuditTest.PeriodComparison, id.ToString(), account.FullName, FinancialData.AreaOf(e, account), cur, exp, priorLabel, set.AnalyticsThresholdPercent,
                    hasPrior && Exceeds(cur, exp, set.AnalyticsThresholdPercent), id);
            }
            foreach (var (name, cur, exp) in new[]
                     {
                         ("Total revenue", current.TotalRevenue, prior.TotalRevenue), ("Total expenses", current.TotalExpenses, prior.TotalExpenses),
                         ("Net income", current.NetIncome, prior.NetIncome), ("Total assets", current.TotalAssets, prior.TotalAssets),
                         ("Total liabilities", current.TotalLiabilities, prior.TotalLiabilities),
                     })
                Line(AuditTest.PeriodComparison, "total/" + name, name, AccountArea.None, cur, exp, priorLabel, set.AnalyticsThresholdPercent, hasPrior && Exceeds(cur, exp, set.AnalyticsThresholdPercent));

            // 2. actual against budget
            if (FindBudget(e) is { } budget)
                foreach (var accountId in budget.AccountIds)
                {
                    var account = Book.FindAccount(accountId);
                    if (account is null || !AccountTypeRules.IsIncomeOrExpense(account.Type)) continue;
                    var planned = Rational.Zero; bool any = false;
                    for (int p = 0; p < budget.NumPeriods; p++)
                        if (budget.GetPeriodStart(p) >= e.PeriodStart && budget.GetPeriodEnd(p) <= e.PeriodEnd && budget.GetValueOrNull(accountId, p) is { } v) { planned += v; any = true; }
                    if (!any) continue;
                    var cur = current.Of(accountId);
                    Line(AuditTest.BudgetComparison, accountId.ToString(), account.FullName, FinancialData.AreaOf(e, account), cur, planned.Abs(), $"budget '{budget.Name}'",
                        set.AnalyticsThresholdPercent, Exceeds(cur, planned.Abs(), set.AnalyticsThresholdPercent), accountId);
                }

            // 3. common-size analysis per area
            foreach (var area in Enum.GetValues<AccountArea>().Where(a => a != AccountArea.None))
            {
                bool incomeStatement = area is AccountArea.Revenue or AccountArea.Expenses;
                Rational baseCur = incomeStatement ? current.TotalRevenue : current.TotalAssets, basePrior = incomeStatement ? prior.TotalRevenue : prior.TotalAssets;
                if (baseCur.IsZero || current.AreaTotal(area).IsZero && prior.AreaTotal(area).IsZero) continue;
                var cur = (current.AreaTotal(area) / baseCur * 100).Reduce();
                var exp = basePrior.IsZero ? Rational.Zero : (prior.AreaTotal(area) / basePrior * 100).Reduce();
                Line(AuditTest.CommonSizeAnalysis, area.ToString(), $"{AuditText.Label(area)} as % of {(incomeStatement ? "revenue" : "total assets")}", area, cur, exp, priorLabel,
                    set.CommonSizeThresholdPoints, hasPrior && !basePrior.IsZero && (cur - exp).Abs() > set.CommonSizeThresholdPoints);
            }

            // 4. ratios
            foreach (var (name, cur, exp) in Ratios(e, current, prior))
                if (cur is { } c)
                    Line(AuditTest.RatioAnalysis, name, name, AccountArea.None, c, exp ?? Rational.Zero, exp is null ? "no prior-period ratio" : priorLabel, set.RatioThresholdPercent,
                        exp is { } x && !x.IsZero && ((c - x) / x).Abs() * 100 > set.RatioThresholdPercent);

            // 5. monthly trend of income and expense accounts
            var months = new List<(DateOnly From, DateOnly To)>();
            for (var m = e.PeriodStart; m <= e.PeriodEnd;)
            {
                var next = new DateOnly(m.Year, m.Month, 1).AddMonths(1);
                months.Add((m, next.AddDays(-1) < e.PeriodEnd ? next.AddDays(-1) : e.PeriodEnd));
                m = next;
            }
            // Each month is compared with the other months only (leave-one-out): the expectation is their median and
            // the spread their median absolute deviation (their mean absolute deviation when more than half of them are
            // equal). A statistic that includes the month under test cannot flag anything in a short period.
            bool trendApplied = months.Count >= MinimumTrendMonths;
            if (trendApplied)
                foreach (var a in Book.Accounts.Where(a => a.HasSplits && AccountTypeRules.IsIncomeOrExpense(a.Type)))
                {
                    int sign = FinancialData.NaturalSign(a.Type);
                    var values = months.Select(m => a.GetBalance(new BalanceQuery { Kind = BalanceKind.NoClosing, From = m.From, AsOf = m.To, ReportCurrency = Book.DefaultCurrency }) * sign).ToList();
                    if (values.All(v => v.IsZero)) continue;
                    for (int i = 0; i < months.Count; i++)
                    {
                        var others = values.Where((_, k) => k != i).ToList();
                        var centre = Median(others);
                        var spread = Median(others.Select(v => (v - centre).Abs()).ToList());
                        if (spread.IsZero) spread = (others.Aggregate(Rational.Zero, (x, v) => x + (v - centre).Abs()) / others.Count).Reduce();
                        var deviation = (values[i] - centre).Abs();
                        if (deviation > set.TrendOutlierFactor * spread && deviation > floor)
                            Line(AuditTest.MonthlyTrend, $"{a.Id}/{months[i].From:yyyy-MM}", $"{a.FullName} {months[i].From:yyyy-MM}", FinancialData.AreaOf(e, a), values[i], centre,
                                "median of the other months of the period", set.TrendOutlierFactor, true, a.Id);
                    }
                }

            foreach (var item in items)
                if (e.Analytics.FirstOrDefault(o => o.Key == item.Key) is { } old)
                {
                    item.Id = old.Id;
                    if (old.Explanation.Length > 0 && old.Current == item.Current && old.Expectation == item.Expectation)
                    { item.Explanation = old.Explanation; item.Corroborated = old.Corroborated; item.ExplainedBy = old.ExplainedBy; item.ExplainedAt = old.ExplainedAt; }
                }
            e.Analytics = items;
            foreach (var test in new[] { AuditTest.PeriodComparison, AuditTest.BudgetComparison, AuditTest.CommonSizeAnalysis, AuditTest.RatioAnalysis, AuditTest.MonthlyTrend })
            {
                var mine = items.Where(i => i.Test == test).ToList();
                if (test == AuditTest.BudgetComparison && mine.Count == 0 && !e.Program.Any(p => p.Test == test)) continue;
                int flagged = mine.Count(i => i.Flagged);
                var spec = ProcedureCatalog.Find(test)!;
                e.TestResults.RemoveAll(r => r.Test == test);
                var result = new TestResult
                {
                    Test = test, Step = spec.Step, Method = spec.Method, RanBy = User, RanAt = Now, PopulationCount = mine.Count, ItemsTested = mine.Count, ExceptionCount = flagged,
                    Conclusion = $"{mine.Count} line(s) analysed; {flagged} fluctuation(s) above the threshold need an explanation." +
                                 (test is AuditTest.PeriodComparison or AuditTest.CommonSizeAnalysis && !hasPrior ? " No prior-period data: no expectation could be formed." : "") +
                                 (test == AuditTest.MonthlyTrend && !trendApplied ? $" The trend analysis could not be applied: the period has {months.Count} month(s) and at least {MinimumTrendMonths} are needed." : ""),
                };
                e.TestResults.Add(result);
                foreach (var p in e.Program.Where(p => p.Test == test && p.Status != ProcedureStatus.NotPerformed)) MarkPerformed(p, result.Conclusion);
            }
            return (IReadOnlyList<AnalyticalItem>)items;
        });

    /// <summary>The monthly trend analysis needs at least this many months in the period (three other months to compare each month with).</summary>
    public const int MinimumTrendMonths = 4;

    private static Rational Median(List<Rational> values)
    {
        var sorted = values.OrderBy(v => v).ToList();
        int n = sorted.Count;
        return n == 0 ? Rational.Zero : n % 2 == 1 ? sorted[n / 2] : ((sorted[n / 2 - 1] + sorted[n / 2]) / 2).Reduce();
    }

    private IEnumerable<(string Name, Rational? Current, Rational? Prior)> Ratios(AuditEngagement e, FinancialSnapshot current, FinancialSnapshot prior)
    {
        static Rational? Div(Rational a, Rational b) => b.IsZero ? null : (a / b).Reduce();
        Rational Types(FinancialSnapshot f, params AccountType[] types) => f.Lines.Where(l => types.Contains(l.Type)).Aggregate(Rational.Zero, (x, l) => x + l.Amount);
        var cogsIds = e.Settings.CostOfSalesAccountIds.Count > 0
            ? e.Settings.CostOfSalesAccountIds.ToHashSet()
            : Book.Accounts.Where(a => a.Type == AccountType.Expense && (a.FullName.Contains("cost of", StringComparison.OrdinalIgnoreCase) || a.FullName.Contains("cogs", StringComparison.OrdinalIgnoreCase))).Select(a => a.Id).ToHashSet();
        Rational Cogs(FinancialSnapshot f) => f.Lines.Where(l => cogsIds.Contains(l.AccountId)).Aggregate(Rational.Zero, (x, l) => x + l.Amount);
        (Rational? Turnover, Rational? Days) Turn(FinancialSnapshot f, AccountArea area, Rational flow)
        {
            var average = (AreaBalance(e, area, f.From.AddDays(-1)) + AreaBalance(e, area, f.To)) / 2;
            var turnover = Div(flow, average);
            int days = f.To.DayNumber - f.From.DayNumber + 1;
            return (turnover, turnover is { } t && !t.IsZero ? (new Rational(days) / t).Reduce() : null);
        }
        Rational Liquid(FinancialSnapshot f, bool inventory) => Types(f, AccountType.Bank, AccountType.Cash, AccountType.Receivable) + (inventory ? f.AreaTotal(AccountArea.Inventory) : Rational.Zero);
        Rational Short(FinancialSnapshot f) => Types(f, AccountType.Payable, AccountType.Credit);

        yield return ("Current ratio (liquidity)", Div(Liquid(current, true), Short(current)), Div(Liquid(prior, true), Short(prior)));
        yield return ("Quick ratio (liquidity)", Div(Liquid(current, false), Short(current)), Div(Liquid(prior, false), Short(prior)));
        if (cogsIds.Count > 0)
            yield return ("Gross margin %", Div((current.TotalRevenue - Cogs(current)) * 100, current.TotalRevenue), Div((prior.TotalRevenue - Cogs(prior)) * 100, prior.TotalRevenue));
        var (rt, rd) = Turn(current, AccountArea.Receivables, current.TotalRevenue);
        var (prt, prd) = Turn(prior, AccountArea.Receivables, prior.TotalRevenue);
        yield return ("Receivable turnover", rt, prt);
        yield return ("Receivable days", rd, prd);
        var (pt, pd) = Turn(current, AccountArea.Payables, cogsIds.Count > 0 ? Cogs(current) : current.TotalExpenses);
        var (ppt, ppd) = Turn(prior, AccountArea.Payables, cogsIds.Count > 0 ? Cogs(prior) : prior.TotalExpenses);
        yield return ("Payable turnover", pt, ppt);
        yield return ("Payable days", pd, ppd);
        yield return ("Debt to equity", Div(current.TotalLiabilities, current.Equity), Div(prior.TotalLiabilities, prior.Equity));
        yield return ("Expense ratio %", Div(current.TotalExpenses * 100, current.TotalRevenue), Div(prior.TotalExpenses * 100, prior.TotalRevenue));
    }

    /// <summary>Records the auditor's explanation of a fluctuation and whether it was corroborated by other evidence.</summary>
    public void ExplainFluctuation(AuditEngagement e, Guid itemId, string explanation, bool corroborated = true)
    {
        if (string.IsNullOrWhiteSpace(explanation)) throw BadArgument("An explanation is required.");
        Change(e, "analytics.explained", itemId.ToString(), AnalyticsStep, () =>
        {
            Open(e, AnalyticsStep);
            var item = e.Analytics.FirstOrDefault(a => a.Id == itemId) ?? throw new AccountingException(ErrorCode.NotFound, "Analytical item not found.");
            item.Explanation = explanation; item.Corroborated = corroborated; item.ExplainedBy = User; item.ExplainedAt = Now;
        });
    }

    // ------------------------------------------------------------------------------------------ cash and bank

    /// <summary>
    /// Re-performs the bank reconciliation of an account against the bank statement: book balance at the statement
    /// date = statement balance + book entries not yet reconciled at that date (deposits in transit less outstanding
    /// cheques). A difference is a finding. <paramref name="statementBalance"/> is in raw sign (positive = asset).
    /// </summary>
    public BankReconciliationReperformance ReperformBankReconciliation(AuditEngagement e, Account account, DateOnly statementDate, Rational statementBalance, string statementReference = "") =>
        Change(e, "bank-reconciliation.reperformed", account.FullName, DetailsStep, () =>
        {
            Open(e, DetailsStep);
            var outstanding = account.Splits.Where(s => s.Transaction.PostedDate <= statementDate && !s.Transaction.IsVoided
                                                        && (s.ReconcileState != ReconcileState.Reconciled || s.ReconciledDate > statementDate)).ToList();
            var sum = outstanding.Aggregate(Rational.Zero, (a, s) => a + s.Amount);
            var book = account.GetBalanceAsOf(statementDate);
            var r = new BankReconciliationReperformance
            {
                AccountId = account.Id, StatementDate = statementDate, StatementBalance = statementBalance, BookBalance = book, OutstandingItems = sum,
                OutstandingSplitIds = outstanding.Select(s => s.Id).ToList(), Difference = book - (statementBalance + sum), StatementReference = statementReference ?? "",
                PerformedBy = User, PerformedAt = Now,
            };
            e.BankReconciliations.RemoveAll(x => x.AccountId == account.Id);
            e.BankReconciliations.Add(r);
            var findings = e.BankReconciliations.Where(x => !x.Difference.IsZero).Select(x => Finding(AuditTest.BankReconciliationReperformance, "bank-reconciliation-difference", x.AccountId.ToString(),
                "Bank reconciliation does not agree", $"{Book.FindAccount(x.AccountId)?.FullName}: book balance {Money(x.BookBalance)} at {Iso(x.StatementDate)}, statement {Money(x.StatementBalance)}, " +
                $"outstanding items {Money(x.OutstandingItems)}; unexplained difference {Money(x.Difference)}.", FindingSeverity.High, AccountArea.CashAndBank, x.Difference, accountId: x.AccountId)).ToList();
            Record(e, AuditTest.BankReconciliationReperformance, findings, BankAccounts(e).Count, Rational.Zero, e.BankReconciliations.Count, Rational.Zero, "Bank reconciliations re-performed.", AccountArea.CashAndBank);
            return r;
        });

    private List<Account> BankAccounts(AuditEngagement e) =>
        Book.Accounts.Where(a => a.Type == AccountType.Bank && a.HasSplits && (!a.GetBalanceAsOf(e.PeriodEnd).IsZero || a.Splits.Any(s => InPeriod(e, s.Transaction.PostedDate)))).ToList();

    // ------------------------------------------------------------------------------------------ confirmations

    private static AuditTest? ConfirmationTest(AccountArea area) => area switch
    {
        AccountArea.CashAndBank => AuditTest.BankConfirmation, AccountArea.Receivables => AuditTest.ReceivableConfirmation, _ => null,
    };

    /// <summary>Adds a confirmation request to the log (bank, customer, vendor, custodian, lawyer ...).</summary>
    public ConfirmationRequest AddConfirmation(AuditEngagement e, AccountArea area, string partyName, Rational bookAmount, Guid? accountId = null, Guid? partyId = null, DateOnly? sentOn = null) =>
        Change(e, "confirmation.sent", partyName, DetailsStep, () =>
        {
            Open(e, DetailsStep);
            var c = new ConfirmationRequest { Area = area, PartyName = partyName, BookAmount = bookAmount, AccountId = accountId, PartyId = partyId, SentOn = sentOn ?? Book.Clock.Today() };
            e.Confirmations.Add(c);
            return c;
        });

    /// <summary>Creates one bank confirmation request per bank account with the book balance at period end.</summary>
    public IReadOnlyList<ConfirmationRequest> SelectBankConfirmations(AuditEngagement e) =>
        Change(e, "confirmations.selected", "bank", DetailsStep, () =>
        {
            Open(e, DetailsStep);
            var added = new List<ConfirmationRequest>();
            foreach (var a in BankAccounts(e).Where(a => !e.Confirmations.Any(c => c.AccountId == a.Id && c.Area == AccountArea.CashAndBank)))
            {
                var c = new ConfirmationRequest { Area = AccountArea.CashAndBank, PartyName = a.FullName, BookAmount = a.GetBalanceAsOf(e.PeriodEnd), AccountId = a.Id, SentOn = Book.Clock.Today() };
                e.Confirmations.Add(c); added.Add(c);
            }
            if (!e.Confirmations.Any(c => c.Area == AccountArea.CashAndBank))
                Record(e, AuditTest.BankConfirmation, new List<AuditFinding>(), 0, Rational.Zero, 0, Rational.Zero, "No bank balances to confirm.", AccountArea.CashAndBank);
            return (IReadOnlyList<ConfirmationRequest>)added;
        });

    /// <summary>
    /// Selects customers for receivable confirmation from the balances open at period end (Business aging), by
    /// monetary-unit sampling unless another method is given, and creates the confirmation requests. The selection
    /// (population, method, seed, interval) is stored in <see cref="AuditEngagement.ConfirmationSelections"/>; when
    /// fewer customers than the population are confirmed, the differences found are projected to the whole ledger.
    /// </summary>
    public IReadOnlyList<ConfirmationRequest> SelectReceivableConfirmations(AuditEngagement e, TestOptions? options = null) =>
        Change(e, "confirmations.selected", "receivables", DetailsStep, () =>
        {
            Open(e, DetailsStep);
            var balances = Biz.GetAging(new AgingOptions { Receivable = true, ReportDate = e.PeriodEnd }).Rows
                .GroupBy(r => r.Owner.Id).Select(g => (Id: g.Key, Name: g.First().OwnerName, Account: g.First().Account.Id, Amount: g.Aggregate(Rational.Zero, (a, r) => a + r.Buckets.Total)))
                .Where(x => !x.Amount.IsZero).OrderBy(x => x.Name, StringComparer.Ordinal).ToList();
            var pick = Pick(e, AuditTest.ReceivableConfirmation, balances, x => x.Id, x => x.Amount, options ?? new TestOptions { Method = SamplingMethod.MonetaryUnit });
            // how the sample was drawn is kept: the result describes the receivable ledger, and differences are projected to it
            e.ConfirmationSelections.RemoveAll(x => x.Area == AccountArea.Receivables);
            e.ConfirmationSelections.Add(new ConfirmationSelection
            {
                Area = AccountArea.Receivables, Method = pick.Method, Seed = pick.Seed, PopulationCount = pick.PopulationCount, PopulationValue = pick.PopulationValue,
                Interval = pick.Interval, SelectedCount = pick.Items.Count,
            });
            var added = new List<ConfirmationRequest>();
            foreach (var x in pick.Items.Where(x => !e.Confirmations.Any(c => c.PartyId == x.Id && c.Area == AccountArea.Receivables)))
            {
                var c = new ConfirmationRequest { Area = AccountArea.Receivables, PartyName = x.Name, PartyId = x.Id, AccountId = x.Account, BookAmount = x.Amount, SentOn = Book.Clock.Today() };
                e.Confirmations.Add(c); added.Add(c);
            }
            if (!e.Confirmations.Any(c => c.Area == AccountArea.Receivables))
                Record(e, AuditTest.ReceivableConfirmation, new List<AuditFinding>(), 0, Rational.Zero, 0, Rational.Zero, "No receivable balances open at period end to confirm.", AccountArea.Receivables);
            return (IReadOnlyList<ConfirmationRequest>)added;
        });

    private ConfirmationRequest Confirmation(AuditEngagement e, Guid id) =>
        e.Confirmations.FirstOrDefault(c => c.Id == id) ?? throw new AccountingException(ErrorCode.NotFound, "Confirmation not found.");

    /// <summary>Records the reply to a confirmation. A difference between the book and the confirmed amount becomes a finding and must be resolved.</summary>
    public void RecordConfirmationReply(AuditEngagement e, Guid confirmationId, Rational confirmedAmount, DateOnly? repliedOn = null) =>
        Change(e, "confirmation.reply", confirmationId.ToString(), DetailsStep, () =>
        {
            Open(e, DetailsStep);
            var c = Confirmation(e, confirmationId);
            c.Status = ConfirmationStatus.Received; c.ConfirmedAmount = confirmedAmount; c.RepliedOn = repliedOn ?? Book.Clock.Today();
            c.Difference = c.BookAmount - confirmedAmount; c.Resolved = c.Difference.Value.IsZero;
            SyncConfirmations(e, c.Area);
        });

    /// <summary>Records the explanation of a confirmation difference (timing difference, payment in transit ...); a difference that is a real error should also be added as a misstatement.</summary>
    public void ResolveConfirmationDifference(AuditEngagement e, Guid confirmationId, string explanation)
    {
        if (string.IsNullOrWhiteSpace(explanation)) throw BadArgument("An explanation is required.");
        Change(e, "confirmation.resolved", confirmationId.ToString(), DetailsStep, () =>
        {
            Open(e, DetailsStep);
            var c = Confirmation(e, confirmationId);
            c.Explanation = explanation; c.Resolved = true;
            SyncConfirmations(e, c.Area);
        });
    }

    /// <summary>
    /// Records that no reply was received. Either alternative procedures (<see cref="RecordAlternativeProcedures"/>)
    /// or a scope limitation (<see cref="RecordConfirmationScopeLimitation"/>) must follow.
    /// </summary>
    public void RecordNoReply(AuditEngagement e, Guid confirmationId) =>
        Change(e, "confirmation.no-reply", confirmationId.ToString(), DetailsStep, () =>
        {
            Open(e, DetailsStep);
            var c = Confirmation(e, confirmationId);
            c.Status = ConfirmationStatus.NoReply;
            SyncConfirmations(e, c.Area);
        });

    /// <summary>Records the alternative procedures performed for a confirmation without reply (e.g. subsequent receipts, inspection of documents).</summary>
    public void RecordAlternativeProcedures(AuditEngagement e, Guid confirmationId, string description)
    {
        if (string.IsNullOrWhiteSpace(description)) throw BadArgument("Describe the alternative procedures.");
        Change(e, "confirmation.alternative", confirmationId.ToString(), DetailsStep, () =>
        {
            Open(e, DetailsStep);
            var c = Confirmation(e, confirmationId);
            c.Status = ConfirmationStatus.AlternativeProceduresPerformed; c.Explanation = description; c.Resolved = true;
            SyncConfirmations(e, c.Area);
        });
    }

    /// <summary>
    /// Records that neither a reply nor alternative evidence could be obtained for a confirmation: the request gets
    /// the terminal status <see cref="ConfirmationStatus.ScopeLimitation"/> and a limitation of scope linked to it is
    /// added to the register (it influences the opinion until it is resolved).
    /// </summary>
    public ScopeLimitation RecordConfirmationScopeLimitation(AuditEngagement e, Guid confirmationId, ScopeSignificance significance, string reason, bool imposedByClient = false)
    {
        if (string.IsNullOrWhiteSpace(reason)) throw BadArgument("A reason is required.");
        return Change(e, "confirmation.scope-limitation", confirmationId.ToString(), DetailsStep, () =>
        {
            Open(e, DetailsStep);
            var c = Confirmation(e, confirmationId);
            if (c.Status is not (ConfirmationStatus.Sent or ConfirmationStatus.NoReply)) throw Invalid("Only a confirmation without reply can be recorded as a scope limitation.");
            TouchConclusion(e);
            c.Status = ConfirmationStatus.ScopeLimitation; c.Explanation = reason; c.Resolved = true;
            var limitation = new ScopeLimitation
            {
                Description = $"Confirmation of {c.PartyName} ({Money(c.BookAmount)}) not obtained and no alternative evidence: {reason}", Area = c.Area, Significance = significance,
                ImposedByClient = imposedByClient, ConfirmationId = c.Id,
            };
            e.ScopeLimitations.Add(limitation);
            SyncConfirmations(e, c.Area);
            return limitation;
        });
    }

    // Records the result of the confirmation procedure of an area once no request is outstanding (sent, or without
    // reply and without a decision on alternative procedures or a scope limitation).
    private void SyncConfirmations(AuditEngagement e, AccountArea area)
    {
        if (ConfirmationTest(area) is not { } test) return;
        var all = e.Confirmations.Where(c => c.Area == area).ToList();
        if (all.Any(c => c.Status is ConfirmationStatus.Sent or ConfirmationStatus.NoReply)) return;
        var findings = all.Where(c => c.Difference is { IsZero: false }).Select(c =>
        {
            var f = Finding(test, "confirmation-difference", c.Id.ToString(), "Confirmed amount differs from the books",
                $"{c.PartyName}: books {Money(c.BookAmount)}, confirmed {Money(c.ConfirmedAmount ?? Rational.Zero)}, difference {Money(c.Difference!.Value)}.", FindingSeverity.High, area, c.Difference, accountId: c.AccountId, entityId: c.PartyId);
            if (c.Resolved && c.Explanation.Length > 0) { f.Disposition = FindingDisposition.Explained; f.Explanation = c.Explanation; f.ResolvedBy = User; f.ResolvedAt = Now; f.Amount = null; }
            return f;
        }).ToList();
        var value = all.Aggregate(Rational.Zero, (a, c) => a + c.BookAmount.Abs());
        // a sample drawn by SelectReceivableConfirmations: the result is about the ledger the sample was drawn from
        var selection = e.ConfirmationSelections.LastOrDefault(x => x.Area == area);
        bool sampled = selection is { Method: not null } && selection.PopulationCount > all.Count;
        var r = Record(e, test, findings, sampled ? selection!.PopulationCount : all.Count, sampled ? selection!.PopulationValue : value, all.Count, value, "Confirmations.", area,
            sampled ? selection!.Method : null, sampled ? selection!.Seed : null);
        int received = all.Count(c => c.Status == ConfirmationStatus.Received), alternative = all.Count(c => c.Status == ConfirmationStatus.AlternativeProceduresPerformed),
            limited = all.Count(c => c.Status == ConfirmationStatus.ScopeLimitation), differences = findings.Count(f => f.Disposition != FindingDisposition.Explained);
        r.Conclusion = $"{all.Count} confirmation(s) requested" + (sampled ? $" of {selection!.PopulationCount} balance(s) ({selection.Method} sample, seed {selection.Seed})" : "") +
                       $": {received} replied, {alternative} covered by alternative procedures, {limited} recorded as a scope limitation. " +
                       (received + alternative == 0 ? "No reply and no alternative evidence was obtained: the procedure provides no evidence."
                           : differences == 0 ? "No unexplained differences."
                           : $"{differences} unexplained difference(s), known misstatement {Money(r.KnownMisstatement)}, projected {Money(r.ProjectedMisstatement)}.");
        foreach (var p in e.Program.Where(p => p.Test == test && p.Status == ProcedureStatus.Performed && (p.Area == area || p.Area == AccountArea.None))) p.ResultSummary = r.Conclusion;
    }

    // ------------------------------------------------------------------------------------------ receivables

    /// <summary>
    /// Aging and allowance review: ages the receivables at period end (Business aging), recomputes the expected
    /// allowance with the loss rates of the settings and compares it with the allowance recorded in the allowance
    /// accounts named in the settings.
    /// </summary>
    public TestResult RunAgingAndAllowanceReview(AuditEngagement e) =>
        RunTest(e, DetailsStep, AuditTest.AgingAndAllowanceReview, () =>
        {
            const AuditTest test = AuditTest.AgingAndAllowanceReview;
            var aging = Biz.GetAging(new AgingOptions { Receivable = true, ReportDate = e.PeriodEnd });
            var total = aging.Rows.Aggregate(AgingBuckets.Empty, (a, r) => a.Add(r.Buckets));
            var rates = e.Settings.AllowanceRates;
            Rational Rate(int i) => i < rates.Count ? rates[i] : Rational.Zero;
            var expected = ((total.Current * Rate(0) + total.Days0To30 * Rate(1) + total.Days31To60 * Rate(2) + total.Days61To90 * Rate(3) + total.Days91Plus * Rate(4)) / 100).ConvertTo(Book.DefaultCurrency.Fraction);
            var recorded = e.Settings.AllowanceAccountIds.Select(id => Book.FindAccount(id)).Where(a => a is not null)
                .Aggregate(Rational.Zero, (x, a) => x - a!.GetBalance(new BalanceQuery { AsOf = e.PeriodEnd, ReportCurrency = Book.DefaultCurrency }));
            var findings = new List<AuditFinding>();
            var shortfall = expected - recorded;
            string detail = $"Receivables {Money(total.Total)}: current {Money(total.Current)}, 0-30 {Money(total.Days0To30)}, 31-60 {Money(total.Days31To60)}, 61-90 {Money(total.Days61To90)}, over 90 {Money(total.Days91Plus)}. " +
                            $"Expected allowance {Money(expected)}, recorded {Money(recorded)}.";
            if (shortfall > Trivial(e))
                findings.Add(Finding(test, "allowance-shortfall", "allowance", "Allowance for doubtful accounts appears insufficient", detail, FindingSeverity.Medium, AccountArea.Receivables, shortfall));
            else if (-shortfall > Trivial(e) && !expected.IsZero)
                findings.Add(Finding(test, "allowance-excess", "allowance", "Allowance for doubtful accounts appears excessive", detail, FindingSeverity.Low, AccountArea.Receivables, shortfall));
            var r = Record(e, test, findings, aging.Rows.Count, total.Total, aging.Rows.Count, total.Total, "Aging at period end.", AccountArea.Receivables);
            r.Conclusion = detail + (findings.Count == 0 ? " The allowance is reasonable." : " See finding.");
            return r;
        });

    /// <summary>
    /// Subsequent receipts (tracing in the subsequent period): receivables open at period end are traced to cash
    /// received up to <paramref name="asOf"/> (default: the earlier of today and the end of the subsequent period).
    /// An amount still uncollected and overdue is a finding (existence or valuation in doubt).
    /// </summary>
    public TestResult RunSubsequentReceiptsTest(AuditEngagement e, DateOnly? asOf = null) =>
        RunTest(e, DetailsStep, AuditTest.SubsequentReceipts, () =>
        {
            const AuditTest test = AuditTest.SubsequentReceipts;
            var until = asOf ?? Min(Book.Clock.Today(), e.PeriodEnd.AddDays(e.Settings.SubsequentPeriodDays));
            if (until <= e.PeriodEnd) throw Invalid("The subsequent period has not started yet; run this test after period end.");
            var findings = new List<AuditFinding>();
            int open = 0; Rational openValue = Rational.Zero, collected = Rational.Zero;
            foreach (var inv in Biz.Invoices.Where(i => i.IsPosted && i.DatePosted <= e.PeriodEnd && IsCustomerDoc(i) && !i.IsCreditNote))
            {
                var splits = Biz.GetPostedLot(inv)?.GetSplits(Book) ?? Array.Empty<Split>();
                var atEnd = splits.Where(s => s.Transaction.PostedDate <= e.PeriodEnd).Aggregate(Rational.Zero, (a, s) => a + s.Amount);
                if (!atEnd.IsPositive) continue;
                open++; openValue += atEnd;
                var received = -splits.Where(s => s.Transaction.PostedDate > e.PeriodEnd && s.Transaction.PostedDate <= until).Aggregate(Rational.Zero, (a, s) => a + s.Amount);
                collected += received;
                var remaining = atEnd - received;
                if (remaining > Trivial(e) && Biz.GetDueDate(inv) is { } due && due < until)
                    findings.Add(Finding(test, "uncollected-after-period-end", inv.Id.ToString(), "Receivable not collected in the subsequent period",
                        $"{DocName(inv)}: {Money(atEnd)} open at period end, {Money(received)} received by {Iso(until)}, {Money(remaining)} still open and due since {Iso(due)}.",
                        FindingSeverity.Medium, AccountArea.Receivables, transactionId: inv.PostedTransactionId, entityId: inv.Id));
            }
            var r = Record(e, test, findings, open, openValue, open, openValue, $"Receivables open at period end traced to receipts up to {Iso(until)}.", AccountArea.Receivables);
            r.Conclusion += $" {Money(collected)} of {Money(openValue)} collected.";
            return r;
        });

    private static DateOnly Min(DateOnly a, DateOnly b) => a < b ? a : b;

    // ------------------------------------------------------------------------------------------ payables

    /// <summary>
    /// Search for unrecorded liabilities: vendor and employee documents posted in the subsequent period but dated in
    /// the audited period are unrecorded liabilities; payments of the subsequent period booked straight to expense
    /// are listed for inspection.
    /// </summary>
    public TestResult RunUnrecordedLiabilitiesSearch(AuditEngagement e) =>
        RunTest(e, DetailsStep, AuditTest.UnrecordedLiabilitiesSearch, () =>
        {
            const AuditTest test = AuditTest.UnrecordedLiabilitiesSearch;
            var until = e.PeriodEnd.AddDays(e.Settings.SubsequentPeriodDays);
            var findings = new List<AuditFinding>();
            var docs = Biz.Invoices.Where(i => i.IsPosted && !IsCustomerDoc(i) && i.DatePosted > e.PeriodEnd && i.DatePosted <= until).ToList();
            foreach (var inv in docs.Where(i => i.DateOpened <= e.PeriodEnd))
            {
                var total = Biz.GetTotals(inv).Total;
                findings.Add(Finding(test, "unrecorded-liability", inv.Id.ToString(), "Liability of the period recorded after period end",
                    $"{DocName(inv)} of {Money(total)} is dated {Iso(inv.DateOpened!.Value)} but was recorded on {Iso(inv.DatePosted!.Value)}.", FindingSeverity.High, AccountArea.Payables,
                    -total * (inv.IsCreditNote ? -1 : 1), inv.PostedTransactionId, entityId: inv.Id));
            }
            var payments = Book.Transactions.Where(t => t.PostedDate > e.PeriodEnd && t.PostedDate <= until && !t.IsVoided && IsManual(t)
                                                        && t.Splits.Any(s => s.Account is { } a && IsCashType(a.Type) && s.Value.IsNegative)
                                                        && t.Splits.Any(s => s.Account?.Type == AccountType.Expense && s.Value.IsPositive)).ToList();
            foreach (var t in payments.Where(t => Magnitude(t) > Trivial(e)))
                findings.Add(Finding(test, "subsequent-payment-to-inspect", t.Id.ToString(), "Subsequent payment to inspect",
                    $"{Describe(t)} was paid after period end and booked to expense; inspect the document to see whether it relates to the audited period.", FindingSeverity.Low, AccountArea.Payables, transactionId: t.Id));
            int n = docs.Count + payments.Count;
            return Record(e, test, findings, n, Rational.Zero, n, Rational.Zero, $"Documents and payments from {Iso(e.PeriodEnd.AddDays(1))} to {Iso(until)}.", AccountArea.Payables);
        });

    /// <summary>
    /// Reconciles a vendor statement with the books: the statement balance is compared with the payable to the vendor
    /// at the statement date (Business aging, default period end). A difference is a finding.
    /// </summary>
    public VendorStatementReconciliation ReconcileVendorStatement(AuditEngagement e, Vendor vendor, Rational statementBalance, DateOnly? statementDate = null) =>
        Change(e, "vendor-statement.reconciled", vendor.Name, DetailsStep, () =>
        {
            Open(e, DetailsStep);
            var date = statementDate ?? e.PeriodEnd;
            var book = Biz.GetAging(new AgingOptions { Receivable = false, ReportDate = date, Owner = vendor.Ref, ShowZeroBalances = true }).Rows.Aggregate(Rational.Zero, (a, r) => a + r.Buckets.Total);
            var v = new VendorStatementReconciliation { VendorId = vendor.Id, VendorName = vendor.Name, StatementDate = date, StatementBalance = statementBalance, BookBalance = book, Difference = statementBalance - book };
            e.VendorStatements.RemoveAll(x => x.VendorId == vendor.Id);
            e.VendorStatements.Add(v);
            var findings = e.VendorStatements.Where(x => !x.Difference.IsZero).Select(x => Finding(AuditTest.VendorStatementReconciliation, "vendor-statement-difference", x.VendorId.ToString(),
                "Vendor statement differs from the books", $"{x.VendorName}: statement {Money(x.StatementBalance)} at {Iso(x.StatementDate)}, books {Money(x.BookBalance)}, difference {Money(x.Difference)}.",
                FindingSeverity.High, AccountArea.Payables, -x.Difference, entityId: x.VendorId)).ToList();
            var value = e.VendorStatements.Aggregate(Rational.Zero, (a, x) => a + x.BookBalance.Abs());
            Record(e, AuditTest.VendorStatementReconciliation, findings, e.VendorStatements.Count, value, e.VendorStatements.Count, value, "Vendor statements reconciled.", AccountArea.Payables);
            return v;
        });

    // ------------------------------------------------------------------------------------------ inventory and fixed assets

    /// <summary>
    /// Records a physical count (or inspection) sheet for an inventory or fixed-asset account and compares the counted
    /// value with the book value of the account (with its sub-accounts) at the count date. With
    /// <paramref name="observedByAuditor"/> the auditor attended the count: an evidence item with the method
    /// Observation is added to the working paper and the planned "observe the physical count" procedure of the area
    /// (<see cref="AuditTest.CountObservation"/>) is recorded as performed.
    /// </summary>
    public CountSheet RecordPhysicalCount(AuditEngagement e, Account account, DateOnly countDate, string countedBy, IEnumerable<CountLine> lines, bool observedByAuditor = false) =>
        Change(e, "physical-count.recorded", account.FullName, DetailsStep, () =>
        {
            Open(e, DetailsStep);
            var area = FinancialData.AreaOf(e, account);
            var list = lines.ToList();
            var counted = list.Aggregate(Rational.Zero, (a, l) => a + l.Value).ConvertTo(Book.DefaultCurrency.Fraction);
            var book = NaturalBalance(account, countDate, descendants: true);
            var sheet = new CountSheet { Area = area, AccountId = account.Id, CountDate = countDate, CountedBy = countedBy ?? "", ObservedByAuditor = observedByAuditor, Lines = list, CountedValue = counted, BookValue = book, Difference = book - counted };
            e.CountSheets.RemoveAll(x => x.AccountId == account.Id);
            e.CountSheets.Add(sheet);
            var sheets = e.CountSheets.Where(x => x.Area == area).ToList();
            var findings = sheets.Where(x => !x.Difference.IsZero).Select(x => Finding(AuditTest.PhysicalCount, "count-difference", x.AccountId.ToString(), "Physical count differs from the books",
                $"{Book.FindAccount(x.AccountId)?.FullName}: counted {Money(x.CountedValue)} on {Iso(x.CountDate)}, books {Money(x.BookValue)}, difference {Money(x.Difference)}.",
                FindingSeverity.High, area, x.Difference, accountId: x.AccountId)).ToList();
            var value = sheets.Aggregate(Rational.Zero, (a, x) => a + x.BookValue.Abs());
            Record(e, AuditTest.PhysicalCount, findings, sheets.Count, value, sheets.Count, value, "Count sheets compared with the books.", area);
            string evidenceKey = $"count-observation/{account.Id}";
            var step = e.Step(DetailsStep);
            step.Evidence.RemoveAll(x => x.Key == evidenceKey);
            if (observedByAuditor)
            {
                string summary = $"{User} observed the physical count of {account.FullName} on {Iso(countDate)} (counted by {sheet.CountedBy}).";
                step.Evidence.Add(new EvidenceItem
                {
                    Key = evidenceKey, Method = EvidenceMethod.Observation, Description = summary, AccountIds = { account.Id }, ObtainedFrom = sheet.CountedBy, ObtainedOn = countDate,
                    RecordedBy = User, RecordedAt = Now,
                });
                foreach (var p in e.Program.Where(p => p.Test == AuditTest.CountObservation && p.Area == area && p.Status != ProcedureStatus.NotPerformed)) MarkPerformed(p, summary);
            }
            return sheet;
        });

    /// <summary>
    /// Vouches additions (debits) and disposals (credits) of the period in fixed-asset accounts, at or above the
    /// clearly-trivial threshold, to a supporting document reference. Accumulated-depreciation accounts are left out.
    /// </summary>
    public TestResult RunAdditionsAndDisposalsVouching(AuditEngagement e) =>
        RunTest(e, DetailsStep, AuditTest.AdditionsAndDisposalsVouching, () =>
        {
            const AuditTest test = AuditTest.AdditionsAndDisposalsVouching;
            var splits = Book.Accounts.Where(a => FinancialData.AreaOf(e, a) == AccountArea.FixedAssets && !a.Name.Contains("depreciation", StringComparison.OrdinalIgnoreCase))
                .SelectMany(a => a.Splits).Where(s => InPeriod(e, s.Transaction.PostedDate) && !s.Transaction.IsVoided && !s.Transaction.IsClosing && s.Value.Abs() >= Trivial(e) && !s.Value.IsZero).ToList();
            var findings = splits.Where(s => !IsSupported(s.Transaction)).Select(s => Finding(test, s.Value.IsPositive ? "unsupported-addition" : "unsupported-disposal", s.Id.ToString(),
                s.Value.IsPositive ? "Addition without supporting document" : "Disposal without supporting document",
                $"{Describe(s.Transaction)}: {Money(s.Value.Abs())} in {s.Account!.FullName} has no document reference.", FindingSeverity.Medium, AccountArea.FixedAssets, transactionId: s.Transaction.Id, accountId: s.Account.Id, splitId: s.Id)).ToList();
            var value = splits.Aggregate(Rational.Zero, (a, s) => a + s.Value.Abs());
            return Record(e, test, findings, splits.Count, value, splits.Count, value, "Additions and disposals of the period.", AccountArea.FixedAssets);
        });

    private static int Months(DateOnly from, DateOnly to) => (to.Year - from.Year) * 12 + to.Month - from.Month;

    /// <summary>
    /// Recomputes the depreciation of an asset for the audited period and compares it with the recorded amount.
    /// Straight line: (cost - salvage) / useful life per month in service during the period (the month of entry into
    /// service counts in full, never beyond the useful life). Declining balance: (cost - opening accumulated
    /// depreciation) x annual rate x months / 12, not below the salvage value. Fill in <see cref="DepreciationCheck"/>
    /// except the recomputed amount and the difference.
    /// </summary>
    public DepreciationCheck RecomputeDepreciation(AuditEngagement e, DepreciationCheck check)
    {
        ArgumentNullException.ThrowIfNull(check);
        if (check.Method == DepreciationMethod.StraightLine && check.UsefulLifeMonths <= 0) throw BadArgument("The useful life must be positive.");
        return Change(e, "depreciation.recomputed", check.Asset, DetailsStep, () =>
        {
            Open(e, DetailsStep);
            int fraction = Book.DefaultCurrency.Fraction;
            var start = check.InServiceDate > e.PeriodStart ? check.InServiceDate : e.PeriodStart;
            int months = start > e.PeriodEnd ? 0 : Months(start, e.PeriodEnd) + 1;
            Rational amount;
            if (check.Method == DepreciationMethod.StraightLine)
            {
                int elapsed = check.InServiceDate < e.PeriodStart ? Months(check.InServiceDate, e.PeriodStart) : 0;
                months = Math.Max(0, Math.Min(months, check.UsefulLifeMonths - elapsed));
                amount = (check.Cost - check.SalvageValue) * months / check.UsefulLifeMonths;
            }
            else
            {
                var carrying = check.Cost - check.OpeningAccumulatedDepreciation;
                amount = carrying * check.AnnualRatePercent / 100 * months / 12;
                var floor = carrying - check.SalvageValue;
                if (amount > floor) amount = floor.IsNegative ? Rational.Zero : floor;
            }
            check.RecomputedDepreciation = amount.ConvertTo(fraction);
            check.Difference = check.RecordedDepreciation - check.RecomputedDepreciation;
            e.DepreciationChecks.RemoveAll(x => x.Id == check.Id);
            e.DepreciationChecks.Add(check);
            var findings = e.DepreciationChecks.Where(x => !x.Difference.IsZero).Select(x => Finding(AuditTest.DepreciationRecomputation, "depreciation-difference", x.Id.ToString(),
                "Recorded depreciation differs from the recomputation", $"{x.Asset}: recorded {Money(x.RecordedDepreciation)}, recomputed {Money(x.RecomputedDepreciation)}, difference {Money(x.Difference)}.",
                FindingSeverity.Medium, AccountArea.FixedAssets, -x.Difference)).ToList();
            var value = e.DepreciationChecks.Aggregate(Rational.Zero, (a, x) => a + x.RecordedDepreciation.Abs());
            Record(e, AuditTest.DepreciationRecomputation, findings, e.DepreciationChecks.Count, value, e.DepreciationChecks.Count, value, "Depreciation recomputed.", AccountArea.FixedAssets);
            return check;
        });
    }

    // ------------------------------------------------------------------------------------------ investments

    /// <summary>
    /// Investments: for every security account with a holding at period end the quantity is valued with the price
    /// database (nearest price on or before period end). A missing or stale price and a negative holding are
    /// findings; a market value below the carrying cost is reported for information (valuation).
    /// </summary>
    public TestResult RunInvestmentValuation(AuditEngagement e) =>
        RunTest(e, DetailsStep, AuditTest.InvestmentValuation, () =>
        {
            const AuditTest test = AuditTest.InvestmentValuation;
            var findings = new List<AuditFinding>();
            var accounts = Book.Accounts.Where(a => AccountTypeRules.IsPriced(a.Type) && a.Commodity is not null && !a.GetBalanceAsOf(e.PeriodEnd).IsZero).ToList();
            var value = Rational.Zero;
            foreach (var a in accounts)
            {
                var quantity = a.GetBalanceAsOf(e.PeriodEnd);
                var cost = a.Splits.Where(s => s.Transaction.PostedDate <= e.PeriodEnd).Aggregate(Rational.Zero, (x, s) => x + s.Value);
                if (quantity.IsNegative)
                    findings.Add(Finding(test, "negative-holding", a.Id.ToString(), "Negative holding", $"{a.FullName} shows {quantity.ToDecimalString(4)} units at period end.", FindingSeverity.High, AccountArea.Investments, accountId: a.Id));
                var price = Book.Prices.LookupNearestBefore(a.Commodity!, Book.DefaultCurrency, Book.Clock.EndOfDay(e.PeriodEnd));
                if (price is null)
                {
                    findings.Add(Finding(test, "no-price", a.Id.ToString(), "No price to value the holding", $"{a.FullName}: no price for {a.Commodity!.Mnemonic} on or before {Iso(e.PeriodEnd)}.", FindingSeverity.High, AccountArea.Investments, accountId: a.Id));
                    value += cost.Abs();
                    continue;
                }
                var market = (quantity * price.RateFrom(a.Commodity!)).ConvertTo(Book.DefaultCurrency.Fraction);
                value += market.Abs();
                if (price.Date < e.PeriodEnd.AddDays(-e.Settings.StalePriceDays))
                    findings.Add(Finding(test, "stale-price", a.Id.ToString(), "Stale price", $"{a.FullName}: the latest price is from {Iso(price.Date)}, more than {e.Settings.StalePriceDays} days before period end.",
                        FindingSeverity.Medium, AccountArea.Investments, accountId: a.Id));
                if (cost - market > Trivial(e) && cost.IsPositive)
                    findings.Add(Finding(test, "market-below-cost", a.Id.ToString(), "Market value below carrying cost",
                        $"{a.FullName}: cost {Money(cost)}, market value {Money(market)} at {Money(price.RateFrom(a.Commodity!))}; consider impairment under the reporting framework.", FindingSeverity.Info, AccountArea.Investments, accountId: a.Id));
            }
            return Record(e, test, findings, accounts.Count, value, accounts.Count, value, "Security holdings valued with the price database.", AccountArea.Investments);
        });

    // ------------------------------------------------------------------------------------------ detail sampling

    /// <summary>
    /// Selects a sample of items (splits of the period) from the accounts of an area for a test of details. Method
    /// default: monetary-unit sampling; strata of stratified sampling are the accounts. The sample size defaults to
    /// the one planned in the audit program. A new selection replaces an unevaluated sample of the same area.
    /// </summary>
    public DetailSample SelectDetailSample(AuditEngagement e, AccountArea area, SamplingMethod method = SamplingMethod.MonetaryUnit, int? sampleSize = null, int? seed = null) =>
        Change(e, "sample.selected", $"{area} {method}", DetailsStep, () =>
        {
            Open(e, DetailsStep);
            var splits = Book.Accounts.Where(a => FinancialData.AreaOf(e, a) == area).SelectMany(a => a.Splits)
                .Where(s => InPeriod(e, s.Transaction.PostedDate) && !s.Transaction.IsVoided && !s.Transaction.IsClosing && !s.Value.IsZero)
                .OrderBy(s => s.Transaction.PostedDate).ThenBy(s => s.Transaction.EnteredAt).ThenBy(s => s.Account!.FullName, StringComparer.Ordinal).ThenBy(s => s.Id).ToList();
            var population = splits.Select(s => new SamplingItem(s.Id, s.Value, s.Account!.FullName)).ToList();
            int n = sampleSize ?? e.Program.FirstOrDefault(p => p.Test == AuditTest.DetailSampling && p.Area == area)?.SampleSize ?? PlannedSampleSize(e, area, ProcedureNature.TestOfDetailsOfBalances);
            int s0 = seed ?? unchecked(e.Seed + 101 * (int)area);
            var selection = SamplingService.Select(method, population, n, s0);
            var byId = splits.ToDictionary(s => s.Id);
            var sample = new DetailSample
            {
                Area = area, Method = method, Seed = s0, PopulationCount = selection.PopulationCount, PopulationValue = selection.PopulationValue, Interval = method == SamplingMethod.MonetaryUnit ? selection.Interval : null,
                Items = selection.Items.Select(i => new DetailSampleItem { SplitId = i.Id, AccountId = byId[i.Id].Account!.Id, TransactionId = byId[i.Id].Transaction.Id, Stratum = i.Stratum, BookValue = i.BookValue }).ToList(),
                SelectedBy = User, SelectedAt = Now,
            };
            e.DetailSamples.RemoveAll(x => x.Area == area && !x.Evaluated);
            e.DetailSamples.Add(sample);
            return sample;
        });

    /// <summary>Records the audited value of a sample item and the evidence obtained (invoice, statement ...).</summary>
    public void RecordSampleItem(AuditEngagement e, Guid sampleId, Guid splitId, Rational auditedValue, string evidence) =>
        Change(e, "sample.item-tested", splitId.ToString(), DetailsStep, () =>
        {
            Open(e, DetailsStep);
            var sample = e.DetailSamples.FirstOrDefault(x => x.Id == sampleId) ?? throw new AccountingException(ErrorCode.NotFound, "Sample not found.");
            if (sample.Evaluated) throw Invalid("The sample has already been evaluated.");
            var item = sample.Items.FirstOrDefault(i => i.SplitId == splitId) ?? throw new AccountingException(ErrorCode.NotFound, "Sample item not found.");
            item.AuditedValue = auditedValue; item.Evidence = evidence ?? "";
        });

    /// <summary>Accepts every untested item of a sample at its book value (evidence agreed without exception).</summary>
    public void AcceptRemainingSampleItems(AuditEngagement e, Guid sampleId, string evidence) =>
        Change(e, "sample.items-accepted", sampleId.ToString(), DetailsStep, () =>
        {
            Open(e, DetailsStep);
            var sample = e.DetailSamples.FirstOrDefault(x => x.Id == sampleId) ?? throw new AccountingException(ErrorCode.NotFound, "Sample not found.");
            if (sample.Evaluated) throw Invalid("The sample has already been evaluated.");
            foreach (var i in sample.Items.Where(i => !i.Tested)) { i.AuditedValue = i.BookValue; i.Evidence = evidence ?? ""; }
        });

    /// <summary>
    /// Evaluates a sample once every item has been tested: the misstatements found are projected to the population
    /// (monetary-unit projection for a monetary-unit sample, per-stratum ratio projection for a stratified one, ratio
    /// projection otherwise) and each misstated item becomes a finding.
    /// </summary>
    public TestResult EvaluateDetailSample(AuditEngagement e, Guid sampleId) =>
        RunTest(e, DetailsStep, AuditTest.DetailSampling, () =>
        {
            var sample = e.DetailSamples.FirstOrDefault(x => x.Id == sampleId) ?? throw new AccountingException(ErrorCode.NotFound, "Sample not found.");
            if (sample.Items.Any(i => !i.Tested)) throw Invalid("Every sample item must be tested before the sample is evaluated.");
            var projection = ProjectSample(e, sample, _ => true);
            sample.Evaluated = true; sample.KnownMisstatement = projection.KnownMisstatement; sample.ProjectedMisstatement = projection.ProjectedMisstatement;
            var findings = e.DetailSamples.Where(x => x.Area == sample.Area && x.Evaluated).SelectMany(x => x.Items).Where(i => !i.Misstatement.IsZero).Select(i =>
                Finding(AuditTest.DetailSampling, "detail-misstatement", i.SplitId.ToString(), "Sample item misstated",
                    $"{(Book.FindTransaction(i.TransactionId) is { } t ? Describe(t) : "transaction")} in {Book.FindAccount(i.AccountId)?.FullName}: book {Money(i.BookValue)}, audited {Money(i.AuditedValue!.Value)}. {i.Evidence}",
                    FindingSeverity.High, sample.Area, i.Misstatement, i.TransactionId, i.AccountId, splitId: i.SplitId)).ToList();
            var tested = sample.Items.Aggregate(Rational.Zero, (a, i) => a + i.BookValue.Abs());
            var r = Record(e, AuditTest.DetailSampling, findings, sample.PopulationCount, sample.PopulationValue, sample.Items.Count, tested, $"{sample.Area}: {sample.Method} sample.", sample.Area,
                sample.Items.Count >= sample.PopulationCount ? null : sample.Method, sample.Seed);
            r.Conclusion = $"{sample.Area}: {sample.Items.Count} of {sample.PopulationCount} item(s) tested ({sample.Method}, seed {sample.Seed}); known misstatement {Money(projection.KnownMisstatement)}, " +
                           $"projected {Money(projection.ProjectedMisstatement)}, upper limit {Money(projection.UpperLimit)}.";
            foreach (var p in e.Program.Where(p => p.Test == AuditTest.DetailSampling && p.Area == sample.Area && p.Status == ProcedureStatus.Performed)) p.ResultSummary = r.Conclusion;
            return r;
        });

    // Projects the misstatements of a detail sample to its population with the method the sample was drawn with.
    // Items for which <paramref name="counts"/> is false are taken as correctly stated (e.g. the auditor explained
    // or dismissed the exception).
    private MisstatementProjection ProjectSample(AuditEngagement e, DetailSample sample, Func<DetailSampleItem, bool> counts)
    {
        var observations = sample.Items.Select(i => new SampleObservation(i.BookValue, counts(i) ? i.Misstatement : Rational.Zero, i.Stratum)).ToList();
        var risk = e.Risk(sample.Area)?.PlannedDetectionRisk ?? new Rational(5, 100);
        if (sample.Items.Count >= sample.PopulationCount) return SamplingService.ProjectRatio(observations, observations.Aggregate(Rational.Zero, (a, o) => a + o.BookValue.Abs()));
        if (sample.Method == SamplingMethod.MonetaryUnit && sample.Interval is { } interval) return SamplingService.ProjectMonetaryUnit(observations, interval, risk);
        if (sample.Method == SamplingMethod.Stratified)
        {
            var strata = Book.Accounts.Where(a => FinancialData.AreaOf(e, a) == sample.Area).ToDictionary(a => a.FullName, a => a.Splits
                .Where(s => InPeriod(e, s.Transaction.PostedDate) && !s.Transaction.IsVoided && !s.Transaction.IsClosing).Aggregate(Rational.Zero, (x, s) => x + s.Value.Abs()));
            return SamplingService.ProjectStratified(observations, strata);
        }
        return SamplingService.ProjectRatio(observations, sample.PopulationValue);
    }

    // ------------------------------------------------------------------------------------------ year-end scrutiny and roll-forward

    /// <summary>
    /// Year-end scrutiny: manual journal entries posted in the last days of the period, or posted in the period but
    /// entered after it ended, above the clearly-trivial threshold, that look unusual (round amount, entered on a
    /// weekend or holiday, entered after period end, no description, income or equity moved without a cash or
    /// receivable counterpart). Each is a finding for the auditor to scrutinise and resolve.
    /// </summary>
    public TestResult RunYearEndScrutiny(AuditEngagement e) =>
        RunTest(e, DetailsStep, AuditTest.YearEndScrutiny, () =>
        {
            const AuditTest test = AuditTest.YearEndScrutiny;
            var from = e.PeriodEnd.AddDays(-e.Settings.YearEndScrutinyDays);
            var set = e.Settings;
            var population = PeriodTransactions(e).Where(t => IsManual(t) && (t.PostedDate >= from || EnteredOn(t) > e.PeriodEnd) && Magnitude(t) > Trivial(e)).ToList();
            var findings = new List<AuditFinding>();
            foreach (var t in population)
            {
                var reasons = new List<string>();
                var m = Magnitude(t);
                var on = EnteredOn(t);
                if (set.RoundAmountUnit.IsPositive && m >= set.RoundAmountMinimum && (m / set.RoundAmountUnit).Reduce().Denominator.IsOne) reasons.Add("round amount");
                if (on.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday || set.Holidays.Contains(on)) reasons.Add("entered on a weekend or holiday");
                if (on > e.PeriodEnd) reasons.Add($"entered on {Iso(on)}, after period end");
                if (string.IsNullOrWhiteSpace(t.Description)) reasons.Add("no description");
                bool incomeOrEquity = t.Splits.Any(s => s.Account?.Type is AccountType.Income or AccountType.Equity);
                bool counterpart = t.Splits.Any(s => s.Account is { } a && (IsCashType(a.Type) || AccountTypeRules.IsApAr(a.Type)));
                if (incomeOrEquity && !counterpart) reasons.Add("income or equity adjusted by journal entry");
                if (reasons.Count > 0)
                    findings.Add(Finding(test, "unusual-period-end-entry", t.Id.ToString(), "Unusual entry around period end",
                        $"{Describe(t)}, entered by {t.EnteredBy}: {string.Join(", ", reasons)}.", FindingSeverity.Low, AreaOfTransaction(e, t), transactionId: t.Id));
            }
            var value = population.Aggregate(Rational.Zero, (a, t) => a + Magnitude(t));
            return Record(e, test, findings, population.Count, value, population.Count, value, $"Manual entries from {Iso(from)} and entries made after period end.");
        });

    // Fixes the balances at the interim date as they stand now; the roll-forward later starts from them.
    private void CaptureInterim(AuditEngagement e)
    {
        if (e.InterimDate is not { } interim) throw Invalid("Set the interim date of the engagement first.");
        e.InterimBalances = Book.Accounts.Where(a => a.HasSplits && a.Type != AccountType.Trading)
            .Select(a => new InterimBalance { AccountId = a.Id, AsOf = interim, Balance = a.GetBalanceAsOf(interim), CapturedBy = User, CapturedAt = Now }).ToList();
        Log(e, "interim-balances.captured", $"{e.InterimBalances.Count} account(s) as at {Iso(interim)}", TransactionsStep);
    }

    /// <summary>
    /// Hard close: captures the balance of every account at the interim date as it stands now, i.e. as audited by
    /// the interim work. Call it when the interim work is done (while "Perform substantive tests of transactions" is
    /// open); if it was not called, the balances are captured when that step is completed. The roll-forward starts
    /// from these balances, so an entry dated on or before the interim date that is added, changed or removed later
    /// shows up as a roll-forward difference.
    /// </summary>
    public IReadOnlyList<InterimBalance> CaptureInterimBalances(AuditEngagement e) =>
        Change(e, "interim-balances.capture", "", TransactionsStep, () =>
        {
            Open(e, TransactionsStep);
            CaptureInterim(e);
            return (IReadOnlyList<InterimBalance>)e.InterimBalances;
        });

    /// <summary>
    /// Hard-close support: rolls every account forward from the interim date to period end. The balance audited at
    /// the interim date (captured by <see cref="CaptureInterimBalances"/> or at the sign-off of the substantive tests
    /// of transactions) plus the debits less the credits dated after the interim date must give the period-end
    /// balance; a difference means that entries of the interim period changed after they were audited and is a
    /// finding. Accounts whose movement since the interim date reaches performance materiality are marked as needing
    /// testing: their movements must be vouched with <see cref="RunRollForwardTesting"/> before "Perform tests of
    /// details of balances" can be completed.
    /// </summary>
    public IReadOnlyList<RollForwardLine> PerformRollForward(AuditEngagement e) =>
        Change(e, "roll-forward.performed", "", DetailsStep, () => RollForward(e, e.RollForward.Any(l => l.Tested)));

    /// <summary>
    /// Tests the roll-forward period: performs the roll-forward and, for every account that needs testing, vouches
    /// each transaction dated after the interim date up to period end whose entry in the account is at or above the
    /// clearly-trivial threshold to a supporting document (document reference or business document). A movement
    /// without support is a finding of the roll-forward procedure.
    /// </summary>
    public IReadOnlyList<RollForwardLine> RunRollForwardTesting(AuditEngagement e) =>
        Change(e, "roll-forward.tested", "", DetailsStep, () => RollForward(e, true));

    private IReadOnlyList<RollForwardLine> RollForward(AuditEngagement e, bool vouch)
    {
        Open(e, DetailsStep);
        if (e.InterimDate is not { } interim) throw Invalid("Set the interim date of the engagement first.");
        var threshold = e.Materiality?.PerformanceMateriality ?? Rational.Zero;
        var minimum = Trivial(e);
        bool captured = e.InterimBalances.Count > 0;
        var atInterim = e.InterimBalances.ToDictionary(b => b.AccountId, b => b.Balance);
        var lines = new List<RollForwardLine>();
        var findings = new List<AuditFinding>();
        foreach (var a in Book.Accounts.Where(a => (a.HasSplits || atInterim.ContainsKey(a.Id)) && a.Type != AccountType.Trading))
        {
            var moves = a.Splits.Where(s => s.Transaction.PostedDate > interim && s.Transaction.PostedDate <= e.PeriodEnd).ToList();
            var debits = moves.Where(s => s.Amount.IsPositive).Aggregate(Rational.Zero, (x, s) => x + s.Amount);
            var credits = moves.Where(s => s.Amount.IsNegative).Aggregate(Rational.Zero, (x, s) => x - s.Amount);
            // an account without a captured balance did not exist (or had no entries) when the interim work was done
            var start = captured ? (atInterim.TryGetValue(a.Id, out var b) ? b : Rational.Zero) : a.GetBalanceAsOf(interim);
            var end = a.GetBalanceAsOf(e.PeriodEnd);
            if (start.IsZero && end.IsZero && moves.Count == 0) continue;
            var line = new RollForwardLine
            {
                AccountId = a.Id, AccountName = a.FullName, Area = FinancialData.AreaOf(e, a), InterimBalance = start, Debits = debits, Credits = credits,
                RolledForwardBalance = start + debits - credits, PeriodEndBalance = end, Difference = end - (start + debits - credits), TransactionCount = moves.Select(s => s.Transaction.Id).Distinct().Count(),
                NeedsTesting = !threshold.IsZero && debits + credits >= threshold, InterimBalanceCaptured = captured,
            };
            lines.Add(line);
            if (!line.Difference.IsZero)
                findings.Add(Finding(AuditTest.RollForward, "roll-forward-difference", a.Id.ToString(), "Roll-forward does not reconcile",
                    $"{line.AccountName}: the balance audited at the interim date {Iso(interim)} was {Money(start)}; with the movements since then it gives {Money(line.RolledForwardBalance)} but the period-end balance is {Money(end)}. " +
                    "Entries dated on or before the interim date were added, changed or removed after the interim work.", FindingSeverity.High, line.Area, line.Difference, accountId: a.Id));
            if (!vouch || !line.NeedsTesting) continue;
            foreach (var g in moves.Where(s => !s.Transaction.IsVoided && !s.Transaction.IsClosing && !s.Value.IsZero && s.Value.Abs() >= minimum).GroupBy(s => s.Transaction))
            {
                line.TransactionsTested++;
                if (IsSupported(g.Key)) continue;
                line.UnsupportedCount++;
                findings.Add(Finding(AuditTest.RollForward, "roll-forward-unsupported", $"{a.Id}/{g.Key.Id}", "Movement of the roll-forward period without supporting document",
                    $"{Describe(g.Key)} in {line.AccountName}, entered by {g.Key.EnteredBy}, has no document reference.", FindingSeverity.Medium, line.Area, transactionId: g.Key.Id, accountId: a.Id, splitId: g.First().Id));
            }
            line.Tested = true;
        }
        e.RollForward = lines;
        int needing = lines.Count(l => l.NeedsTesting), tested = lines.Count(l => l.NeedsTesting && l.Tested);
        var r = Record(e, AuditTest.RollForward, findings, lines.Count, Rational.Zero, lines.Count, Rational.Zero, $"Roll-forward from {Iso(interim)} to {Iso(e.PeriodEnd)}.");
        r.Conclusion += (captured ? "" : " The interim balances had not been captured when the interim work was done: they were taken from the ledger as it is now, so later changes to interim-period entries cannot be detected.") +
                        $" {needing} account(s) with movements at or above performance materiality need testing of the roll-forward period; {tested} tested" +
                        (tested > 0 ? $" ({lines.Sum(l => l.TransactionsTested)} transaction(s) vouched, {lines.Sum(l => l.UnsupportedCount)} without support)." : ".");
        foreach (var p in e.Program.Where(p => p.Test == AuditTest.RollForward && p.Status == ProcedureStatus.Performed)) p.ResultSummary = r.Conclusion;
        return lines;
    }
}
