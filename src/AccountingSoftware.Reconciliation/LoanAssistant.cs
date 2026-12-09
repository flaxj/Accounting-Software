using System.Globalization;
using AccountingSoftware.Core;

namespace AccountingSoftware.Reconciliation;

/// <summary>How the loan's interest rate is quoted.</summary>
public enum LoanRateType
{
    /// <summary>Simple rate: period rate = annual rate / payments per year.</summary>
    Simple,
    /// <summary>APR compounded daily.</summary>
    AprDaily,
    /// <summary>APR compounded weekly.</summary>
    AprWeekly,
    /// <summary>APR compounded monthly.</summary>
    AprMonthly,
    /// <summary>APR compounded quarterly.</summary>
    AprQuarterly,
    /// <summary>APR compounded semi-annually.</summary>
    AprSemiannually,
    /// <summary>APR compounded annually.</summary>
    AprAnnually,
}

/// <summary>Fixed or adjustable rate loan.</summary>
public enum LoanType
{
    /// <summary>Fixed rate.</summary>
    Fixed,
    /// <summary>3/1 adjustable.</summary>
    Variable3_1,
    /// <summary>5/1 adjustable.</summary>
    Variable5_1,
    /// <summary>7/1 adjustable.</summary>
    Variable7_1,
    /// <summary>10/1 adjustable.</summary>
    Variable10_1,
}

/// <summary>Unit of the loan length.</summary>
public enum LoanPeriodSize
{
    /// <summary>Months.</summary>
    Months,
    /// <summary>Years.</summary>
    Years,
}

/// <summary>An optional extra payment that goes with a loan (taxes, insurance, ...).</summary>
public sealed class LoanRepayOption
{
    /// <summary>Whether the option is used.</summary>
    public bool Enabled { get; set; }
    /// <summary>Name, e.g. "Taxes".</summary>
    public string Name { get; set; } = "";
    /// <summary>Memo of its splits, e.g. "Tax Payment".</summary>
    public string TxnMemo { get; set; } = "";
    /// <summary>Amount per payment.</summary>
    public Rational Amount { get; set; }
    /// <summary>Pay through the escrow account.</summary>
    public bool ThroughEscrow { get; set; }
    /// <summary>Use <see cref="FromAccountId"/> instead of the loan's repayment source.</summary>
    public bool SpecifySourceAccount { get; set; }
    /// <summary>Account the payment goes to (usually an expense account).</summary>
    public Guid? ToAccountId { get; set; }
    /// <summary>Own source account (when <see cref="SpecifySourceAccount"/>).</summary>
    public Guid? FromAccountId { get; set; }
    /// <summary>Own schedule; null = paid together with the loan payment.</summary>
    public PeriodRecurrence? Schedule { get; set; }
    /// <summary>First date of the own schedule; null = the repayment start date.</summary>
    public DateOnly? StartDate { get; set; }
}

/// <summary>
/// A loan or mortgage set up through the loan assistant. Persisted with the book (discriminator
/// <c>reconciliation.loan</c>). Accounts are referenced by id.
/// </summary>
public sealed class Loan : ModuleEntity
{
    /// <summary>Display name.</summary>
    public string Name { get; set; } = "";
    /// <summary>The loan (liability) account.</summary>
    public Guid? PrimaryAccountId { get; set; }
    /// <summary>Amount borrowed.</summary>
    public Rational Principal { get; set; }
    /// <summary>Annual interest rate in percent (exact, e.g. 6.5).</summary>
    public Rational InterestRate { get; set; }
    /// <summary>How the rate is quoted.</summary>
    public LoanRateType RateType { get; set; } = LoanRateType.Simple;
    /// <summary>Fixed or adjustable. Adjustable loans are scheduled with the initial rate (see module notes).</summary>
    public LoanType Type { get; set; } = LoanType.Fixed;
    /// <summary>Date the loan started.</summary>
    public DateOnly StartDate { get; set; }
    /// <summary>Length of the loan in <see cref="PeriodSize"/> units.</summary>
    public int NumPeriods { get; set; } = 30;
    /// <summary>Unit of <see cref="NumPeriods"/>.</summary>
    public LoanPeriodSize PeriodSize { get; set; } = LoanPeriodSize.Years;
    /// <summary>Months still to be paid; 0 = the whole length.</summary>
    public int MonthsRemaining { get; set; }
    /// <summary>Memo / name stem of the repayment (default "Loan").</summary>
    public string RepaymentMemo { get; set; } = "Loan";
    /// <summary>Account the payments come from.</summary>
    public Guid? RepayFromAccountId { get; set; }
    /// <summary>Account the principal part goes to; null = the primary account.</summary>
    public Guid? RepayPrincipalAccountId { get; set; }
    /// <summary>Expense account for the interest part.</summary>
    public Guid? RepayInterestAccountId { get; set; }
    /// <summary>Route payments through an escrow account.</summary>
    public bool UseEscrow { get; set; }
    /// <summary>The escrow account (required when <see cref="UseEscrow"/>).</summary>
    public Guid? EscrowAccountId { get; set; }
    /// <summary>Repayment frequency (default monthly).</summary>
    public PeriodRecurrence RepaymentSchedule { get; set; } = PeriodRecurrence.Monthly;
    /// <summary>Date of the next (first scheduled) repayment; null = the loan start date.</summary>
    public DateOnly? RepaymentStartDate { get; set; }
    /// <summary>Optional extra payments.</summary>
    public List<LoanRepayOption> Options { get; set; } = new();
    /// <summary>Instance number of the last payment posted through <see cref="LoanAssistant.PostPayment"/> (0 = none).</summary>
    public int LastPostedInstance { get; set; }

    /// <summary>Total length in months.</summary>
    public int TotalMonths => PeriodSize == LoanPeriodSize.Years ? NumPeriods * 12 : NumPeriods;
    /// <summary>Months remaining, defaulting to the whole length.</summary>
    public int EffectiveMonthsRemaining => MonthsRemaining > 0 ? Math.Min(MonthsRemaining, TotalMonths) : TotalMonths;
    /// <summary>First repayment date.</summary>
    public DateOnly EffectiveRepaymentStart => RepaymentStartDate ?? StartDate;

    internal bool RepointAccount(Guid removed, Guid? replacement)
    {
        bool changed = false;
        Guid? Fix(Guid? id) { if (id == removed) { changed = true; return replacement; } return id; }
        PrimaryAccountId = Fix(PrimaryAccountId);
        RepayFromAccountId = Fix(RepayFromAccountId);
        RepayPrincipalAccountId = Fix(RepayPrincipalAccountId);
        RepayInterestAccountId = Fix(RepayInterestAccountId);
        EscrowAccountId = Fix(EscrowAccountId);
        foreach (var o in Options) { o.ToAccountId = Fix(o.ToAccountId); o.FromAccountId = Fix(o.FromAccountId); }
        return changed;
    }
}

/// <summary>The formula texts placed in scheduled-transaction template splits (evaluated by <see cref="ExpressionParser"/> with variable <c>i</c>).</summary>
/// <param name="Payment">Formula of the total payment, <c>pmt( ... )</c>.</param>
/// <param name="Principal">Formula of the principal part, <c>ppmt( ... )</c>.</param>
/// <param name="Interest">Formula of the interest part, <c>ipmt( ... )</c>.</param>
public sealed record LoanFormulas(string Payment, string Principal, string Interest);

/// <summary>One row of the loan review table.</summary>
/// <param name="Instance">Payment number counted from the start of the loan (1-based); 0 for a row holding only option payments.</param>
/// <param name="Date">Payment date.</param>
/// <param name="Payment">Loan payment (principal + interest).</param>
/// <param name="Principal">Principal part.</param>
/// <param name="Interest">Interest part.</param>
/// <param name="Options">Amount per enabled repayment option due on that date, by option name.</param>
public sealed record LoanScheduleRow(int Instance, DateOnly Date, Rational Payment, Rational Principal, Rational Interest,
    IReadOnlyDictionary<string, Rational> Options)
{
    /// <summary>Everything due on that date.</summary>
    public Rational Total => Options.Values.Aggregate(Payment, (a, b) => a + b);
}

/// <summary>A template split of a planned scheduled transaction: exactly one of the two formulas is set.</summary>
/// <param name="AccountId">Account.</param>
/// <param name="Memo">Memo.</param>
/// <param name="DebitFormula">Formula of the debit amount, or null.</param>
/// <param name="CreditFormula">Formula of the credit amount, or null.</param>
public sealed record LoanTemplateSplit(Guid AccountId, string Memo, string? DebitFormula, string? CreditFormula);

/// <summary>A template transaction of a planned scheduled transaction.</summary>
/// <param name="Description">Description.</param>
/// <param name="Splits">Template splits.</param>
public sealed record LoanTemplateTransaction(string Description, IReadOnlyList<LoanTemplateSplit> Splits);

/// <summary>
/// A scheduled transaction the loan assistant wants created. This module does not reference the Scheduling
/// module; the host hands these plans to it (name, recurrence, dates, instance counter and template splits map
/// one to one onto a scheduled transaction).
/// </summary>
/// <param name="Name">Name of the scheduled transaction.</param>
/// <param name="Recurrence">How often it occurs.</param>
/// <param name="StartDate">Start date of the schedule.</param>
/// <param name="LastOccurrence">Date to record as "last occurred" so the next instance falls on the first repayment; null = never occurred.</param>
/// <param name="EndDate">Date of the last occurrence.</param>
/// <param name="InstanceCounter">Instance number of the next occurrence (value of the formula variable <c>i</c>).</param>
/// <param name="RemainingOccurrences">Number of occurrences left.</param>
/// <param name="Transactions">Template transactions created per occurrence.</param>
public sealed record LoanScheduledTransactionPlan(string Name, PeriodRecurrence Recurrence, DateOnly StartDate, DateOnly? LastOccurrence,
    DateOnly EndDate, int InstanceCounter, int RemainingOccurrences, IReadOnlyList<LoanTemplateTransaction> Transactions);

/// <summary>
/// The loan / mortgage repayment assistant: validates the loan data, shows the repayment schedule, produces the
/// scheduled-transaction plans (with <c>pmt</c>/<c>ppmt</c>/<c>ipmt</c> formulas) and can post individual
/// repayments directly.
/// </summary>
public sealed class LoanAssistant
{
    private readonly Book _book;
    private readonly ExpressionParser _parser = new();

    /// <summary>Creates the assistant for a book.</summary>
    public LoanAssistant(Book book)
    {
        _book = book ?? throw new ArgumentNullException(nameof(book));
        ReconciliationModule.Register();
    }

    /// <summary>The loans saved in the book.</summary>
    public IReadOnlyList<Loan> Loans => _book.Collection<Loan>().ToList();

    /// <summary>A new, unsaved loan with the assistant's defaults and the four standard (disabled) repayment options.</summary>
    public Loan NewLoan() => new()
    {
        StartDate = _book.Clock.Today(),
        Options =
        {
            new LoanRepayOption { Name = "Taxes", TxnMemo = "Tax Payment", ThroughEscrow = true },
            new LoanRepayOption { Name = "Insurance", TxnMemo = "Insurance Payment", ThroughEscrow = true },
            new LoanRepayOption { Name = "PMI", TxnMemo = "PMI Payment", ThroughEscrow = true },
            new LoanRepayOption { Name = "Other Expense", TxnMemo = "Miscellaneous Payment", ThroughEscrow = false },
        },
    };

    /// <summary>Checks the loan data page by page. Returns the problems (empty when the loan is complete).</summary>
    public IReadOnlyList<string> Validate(Loan loan)
    {
        ArgumentNullException.ThrowIfNull(loan);
        var errors = new List<string>();
        void Need(Guid? id, string what) { if (id is not { } g || _book.FindAccount(g) is null) errors.Add($"Please select a valid {what} account."); }
        Need(loan.PrimaryAccountId, "loan");
        if (!loan.Principal.IsPositive) errors.Add("The loan amount must be positive.");
        if (loan.InterestRate.IsNegative || loan.InterestRate > 100) errors.Add("The interest rate must be between 0 and 100 percent.");
        if (loan.NumPeriods <= 0) errors.Add("The length of the loan must be positive.");
        if (loan.MonthsRemaining < 0 || loan.MonthsRemaining > loan.TotalMonths) errors.Add("The months remaining must be between 0 and the length of the loan.");
        if (loan.UseEscrow) Need(loan.EscrowAccountId, "escrow");
        Need(loan.RepayFromAccountId, "\"from\"");
        if (loan.RepayPrincipalAccountId is not null) Need(loan.RepayPrincipalAccountId, "\"to\"");
        Need(loan.RepayInterestAccountId, "\"interest\"");
        if (loan.RepaymentSchedule is null || loan.RepaymentSchedule.Multiplier < 1) errors.Add("The repayment schedule is not valid.");
        foreach (var o in loan.Options.Where(o => o.Enabled))
        {
            if (!o.Amount.IsPositive) errors.Add($"The amount of '{o.Name}' must be positive.");
            Need(o.ToAccountId, $"\"to\" ({o.Name})");
            if (o.SpecifySourceAccount) Need(o.FromAccountId, $"\"from\" ({o.Name})");
            if (o.ThroughEscrow && !loan.UseEscrow) errors.Add($"'{o.Name}' is paid through escrow, but the loan has no escrow account.");
        }
        return errors;
    }

    /// <summary>Saves a new loan or the changes to an existing one.</summary>
    /// <exception cref="AccountingException"><see cref="ErrorCode.InvalidArgument"/> with the first validation problem.</exception>
    public Loan Save(Loan loan)
    {
        var errors = Validate(loan);
        if (errors.Count > 0) throw new AccountingException(ErrorCode.InvalidArgument, errors[0]);
        if (string.IsNullOrWhiteSpace(loan.Name)) loan.Name = loan.RepaymentMemo;
        var loans = _book.Collection<Loan>();
        if (loans.Contains(loan.Id)) loans.Update(loan); else loans.Add(loan);
        return loan;
    }

    /// <summary>Removes a saved loan (posted transactions stay).</summary>
    public bool Remove(Loan loan) => _book.Collection<Loan>().Remove(loan.Id);

    // ------------------------------------------------------------------ numbers

    /// <summary>Payments per year of the repayment schedule.</summary>
    public static double PaymentsPerYear(Loan loan) => (loan.RepaymentSchedule ?? PeriodRecurrence.Monthly).PeriodsPerYear;

    /// <summary>Total number of payments over the life of the loan: floor(months x payments-per-year / 12), at least 1.</summary>
    public static int TotalPayments(Loan loan)
    {
        double n = Math.Floor(loan.TotalMonths * PaymentsPerYear(loan) / 12.0 + 1e-9);
        return n > 1 ? (int)n : 1;
    }

    /// <summary>Number of payments still to be made.</summary>
    public static int RemainingPayments(Loan loan)
    {
        double n = Math.Floor(loan.EffectiveMonthsRemaining * PaymentsPerYear(loan) / 12.0 + 1e-9);
        return Math.Clamp(n > 1 ? (int)n : 1, 1, TotalPayments(loan));
    }

    /// <summary>Instance number (1-based, counted from the start of the loan) of the next payment.</summary>
    public static int FirstInstance(Loan loan) => TotalPayments(loan) - RemainingPayments(loan) + 1;

    /// <summary>Interest rate per payment period as a fraction (0.005 = 0.5 %).</summary>
    public static double PeriodRate(Loan loan)
    {
        double rate = loan.InterestRate.ToDouble() / 100.0;
        double ppy = PaymentsPerYear(loan);
        double m = loan.RateType switch
        {
            LoanRateType.AprDaily => 365, LoanRateType.AprWeekly => 52, LoanRateType.AprMonthly => 12,
            LoanRateType.AprQuarterly => 4, LoanRateType.AprSemiannually => 2, LoanRateType.AprAnnually => 1, _ => 0,
        };
        return m == 0 ? rate / ppy : Math.Pow(1.0 + rate / m, m / ppy) - 1.0;
    }

    /// <summary>
    /// The formula texts for the template splits. Simple rate: <c>pmt( rate / ppy : periods : principal : 0 : 0 )</c>;
    /// APR types print the pre-computed period rate instead of <c>rate / ppy</c>. <c>ppmt</c> and <c>ipmt</c>
    /// take the instance variable <c>i</c> as second argument.
    /// </summary>
    public static LoanFormulas GetFormulas(Loan loan)
    {
        ArgumentNullException.ThrowIfNull(loan);
        var inv = CultureInfo.InvariantCulture;
        string periods = TotalPayments(loan).ToString(inv);
        string principal = loan.Principal.ToDecimalString(2);
        string rate;
        if (loan.RateType == LoanRateType.Simple)
        {
            double ppy = PaymentsPerYear(loan);
            string ppyText = Math.Abs(ppy - Math.Round(ppy)) < 1e-9 ? ((long)Math.Round(ppy)).ToString(inv) : ppy.ToString("0.00######", inv);
            rate = $"{(loan.InterestRate / 100).ToDecimalString(5)} / {ppyText}";
        }
        else rate = PeriodRate(loan).ToString("0.0000000000", inv);
        return new LoanFormulas(
            $"pmt( {rate} : {periods} : {principal} : 0 : 0 )",
            $"ppmt( {rate} : i : {periods} : {principal} : 0 : 0 )",
            $"ipmt( {rate} : i : {periods} : {principal} : 0 : 0 )");
    }

    /// <summary>
    /// Payment, principal and interest of payment number <paramref name="instance"/>, evaluated from the formula
    /// texts and rounded to the loan account's currency fraction. Principal is payment minus interest so the three
    /// always agree to the cent. The final instalment (<paramref name="instance"/> = <see cref="TotalPayments"/>)
    /// is trued up: its principal is the loan amount minus the principal parts of all earlier instalments and its
    /// payment is that principal plus the interest, so the principal parts add up to <see cref="Loan.Principal"/>
    /// exactly and the loan account reaches zero.
    /// </summary>
    public (Rational Payment, Rational Principal, Rational Interest) ComputePayment(Loan loan, int instance)
    {
        ArgumentNullException.ThrowIfNull(loan);
        var formulas = GetFormulas(loan);
        int fraction = Fraction(loan);
        Rational Eval(string formula, int i)
        {
            var r = _parser.Evaluate(formula, new Dictionary<string, Rational> { ["i"] = i });
            if (!r.Success) throw new AccountingException(ErrorCode.General, $"The loan formula '{formula}' could not be evaluated: {r.Message}");
            return r.Value.ConvertTo(fraction, RoundingMode.HalfUp);
        }
        var payment = Eval(formulas.Payment, instance);
        var interest = Eval(formulas.Interest, instance);
        int total = TotalPayments(loan);
        if (instance != total) return (payment, payment - interest, interest);
        var repaid = new Rational(0, fraction);
        for (int i = 1; i < total; i++) repaid += payment - Eval(formulas.Interest, i);
        var principal = loan.Principal.ConvertTo(fraction, RoundingMode.HalfUp) - repaid;
        return (principal + interest, principal, interest);
    }

    /// <summary>
    /// The review table: one row per remaining repayment date with payment, principal and interest, plus the
    /// enabled repayment options due on that date (options with their own schedule add rows of their own).
    /// </summary>
    public IReadOnlyList<LoanScheduleRow> Preview(Loan loan)
    {
        ArgumentNullException.ThrowIfNull(loan);
        var schedule = loan.RepaymentSchedule ?? PeriodRecurrence.Monthly;
        int first = FirstInstance(loan), remaining = RemainingPayments(loan);
        var start = loan.EffectiveRepaymentStart;
        var zero = new Rational(0, Fraction(loan));
        var rows = new SortedDictionary<DateOnly, (int Instance, Rational Pay, Rational Princ, Rational Int, Dictionary<string, Rational> Opt)>();
        var enabled = loan.Options.Where(o => o.Enabled).ToList();
        DateOnly end = start;
        for (int k = 0; k < remaining; k++)
        {
            var date = schedule.Occurrence(start, k);
            end = date;
            var (pay, princ, interest) = ComputePayment(loan, first + k);
            var options = new Dictionary<string, Rational>();
            foreach (var o in enabled.Where(o => o.Schedule is null)) options[o.Name] = o.Amount;
            rows[date] = (first + k, pay, princ, interest, options);
        }
        foreach (var o in enabled.Where(o => o.Schedule is not null))
        {
            var optionStart = o.StartDate ?? start;
            for (int k = 0; k < 100_000; k++)
            {
                var date = o.Schedule!.Occurrence(optionStart, k);
                if (date > end) break;
                if (!rows.TryGetValue(date, out var row)) row = (0, zero, zero, zero, new Dictionary<string, Rational>());
                row.Opt[o.Name] = (row.Opt.TryGetValue(o.Name, out var existing) ? existing : zero) + o.Amount;
                rows[date] = row;
            }
        }
        return rows.Select(kv => new LoanScheduleRow(kv.Value.Instance, kv.Key, kv.Value.Pay, kv.Value.Princ, kv.Value.Int, kv.Value.Opt)).ToList();
    }

    // ------------------------------------------------------------------ scheduled-transaction plans

    /// <summary>
    /// The scheduled transactions the assistant creates on "Finish": the repayment itself (one template
    /// transaction, or two when an escrow account is used) including the options paid with it, and one separate
    /// plan per option with its own schedule.
    /// </summary>
    /// <exception cref="AccountingException"><see cref="ErrorCode.InvalidArgument"/> when the loan is incomplete.</exception>
    public IReadOnlyList<LoanScheduledTransactionPlan> BuildPlans(Loan loan)
    {
        var errors = Validate(loan);
        if (errors.Count > 0) throw new AccountingException(ErrorCode.InvalidArgument, errors[0]);
        var formulas = GetFormulas(loan);
        var schedule = loan.RepaymentSchedule;
        string memo = loan.RepaymentMemo;
        Guid from = loan.RepayFromAccountId!.Value;
        Guid principal = loan.RepayPrincipalAccountId ?? loan.PrimaryAccountId!.Value;
        Guid interest = loan.RepayInterestAccountId!.Value;
        int remaining = RemainingPayments(loan);
        var start = loan.EffectiveRepaymentStart;
        var end = schedule.Occurrence(start, remaining - 1);
        var enabled = loan.Options.Where(o => o.Enabled).ToList();
        var withPayment = enabled.Where(o => o.Schedule is null).ToList();
        // option amounts are written with the decimals of the loan account's commodity (as Preview shows them)
        int places = 0;
        for (long unit = 1, fraction = Fraction(loan); unit < fraction; unit *= 10) places++;
        string Money(Rational r) => r.ToDecimalString(places);

        var transactions = new List<LoanTemplateTransaction>();
        if (loan.UseEscrow)
        {
            Guid escrow = loan.EscrowAccountId!.Value;
            // 1: source -> escrow (payment plus the escrowed options)
            string escrowTotal = formulas.Payment + string.Concat(withPayment.Where(o => o.ThroughEscrow && !o.SpecifySourceAccount).Select(o => " + " + Money(o.Amount)));
            var first = new List<LoanTemplateSplit>
            {
                new(from, $"{memo} - Escrow Payment", null, escrowTotal),
                new(escrow, $"{memo} - Escrow Payment", escrowTotal, null),
            };
            foreach (var o in withPayment.Where(o => o.ThroughEscrow && o.SpecifySourceAccount))
            {
                first.Add(new(o.FromAccountId!.Value, o.TxnMemo, null, Money(o.Amount)));
                first.Add(new(escrow, o.TxnMemo, Money(o.Amount), null));
            }
            transactions.Add(new LoanTemplateTransaction($"{memo} - Escrow Payment", first));
            // 2: escrow -> principal, interest and escrowed options
            var second = new List<LoanTemplateSplit>
            {
                new(escrow, $"{memo} - Payment", null, formulas.Payment),
                new(principal, $"{memo} - Principal", formulas.Principal, null),
                new(interest, $"{memo} - Interest", formulas.Interest, null),
            };
            foreach (var o in withPayment)
            {
                Guid source = o.ThroughEscrow ? escrow : o.SpecifySourceAccount ? o.FromAccountId!.Value : from;
                second.Add(new(source, o.TxnMemo, null, Money(o.Amount)));
                second.Add(new(o.ToAccountId!.Value, o.TxnMemo, Money(o.Amount), null));
            }
            transactions.Add(new LoanTemplateTransaction($"{memo} - Payment", second));
        }
        else
        {
            var splits = new List<LoanTemplateSplit>
            {
                new(from, $"{memo} - Payment", null, formulas.Payment),
                new(principal, $"{memo} - Principal", formulas.Principal, null),
                new(interest, $"{memo} - Interest", formulas.Interest, null),
            };
            foreach (var o in withPayment)
            {
                splits.Add(new(o.SpecifySourceAccount ? o.FromAccountId!.Value : from, o.TxnMemo, null, Money(o.Amount)));
                splits.Add(new(o.ToAccountId!.Value, o.TxnMemo, Money(o.Amount), null));
            }
            transactions.Add(new LoanTemplateTransaction($"{memo} - Payment", splits));
        }

        var plans = new List<LoanScheduledTransactionPlan>
        {
            new(memo, schedule, loan.StartDate, schedule.Occurrence(start, -1), end, FirstInstance(loan), remaining, transactions),
        };
        foreach (var o in enabled.Where(o => o.Schedule is not null))
        {
            var optionStart = o.StartDate ?? start;
            int count = 0;
            while (count < 100_000 && o.Schedule!.Occurrence(optionStart, count) <= end) count++;
            Guid source = o.ThroughEscrow && loan.UseEscrow ? loan.EscrowAccountId!.Value : o.SpecifySourceAccount ? o.FromAccountId!.Value : from;
            var splits = new List<LoanTemplateSplit>
            {
                new(source, o.TxnMemo, null, Money(o.Amount)),
                new(o.ToAccountId!.Value, o.TxnMemo, Money(o.Amount), null),
            };
            plans.Add(new LoanScheduledTransactionPlan($"{memo} - {o.Name}", o.Schedule!, optionStart, null,
                count > 0 ? o.Schedule!.Occurrence(optionStart, count - 1) : optionStart, 1, count,
                new[] { new LoanTemplateTransaction($"{memo} - {o.Name}", splits) }));
        }
        return plans;
    }

    /// <summary>
    /// Posts the transactions of one repayment (the template transactions of the main plan, formulas evaluated
    /// for <paramref name="instance"/>). Hosts without the Scheduling module use this to record payments.
    /// </summary>
    /// <param name="loan">A complete loan.</param>
    /// <param name="instance">Payment number counted from the start of the loan; null = the next unposted one.</param>
    /// <param name="date">Posting date; null = the scheduled date of that payment.</param>
    /// <returns>The posted transactions (two when an escrow account is used).</returns>
    public IReadOnlyList<Transaction> PostPayment(Loan loan, int? instance = null, DateOnly? date = null)
    {
        var plan = BuildPlans(loan)[0];
        int first = FirstInstance(loan);
        int n = instance ?? Math.Max(first, loan.LastPostedInstance + 1);
        if (n < 1 || n > TotalPayments(loan)) throw new AccountingException(ErrorCode.InvalidArgument, $"The loan has no payment number {n}.");
        var when = date ?? loan.RepaymentSchedule.Occurrence(loan.EffectiveRepaymentStart, n - first);
        var (payment, principalPart, interestPart) = ComputePayment(loan, n);
        var formulas = GetFormulas(loan);
        var vars = new Dictionary<string, Rational> { ["i"] = n };
        int fraction = Fraction(loan);
        Rational Amount(string formula)
        {
            // keep the three loan figures consistent to the cent
            if (formula == formulas.Payment) return payment;
            if (formula == formulas.Principal) return principalPart;
            if (formula == formulas.Interest) return interestPart;
            if (formula.StartsWith(formulas.Payment + " + ", StringComparison.Ordinal))
                return payment + _parser.Evaluate(formula[(formulas.Payment.Length + 3)..], vars).Value.ConvertTo(fraction, RoundingMode.HalfUp);
            var r = _parser.Evaluate(formula, vars);
            if (!r.Success) throw new AccountingException(ErrorCode.General, $"The formula '{formula}' could not be evaluated: {r.Message}");
            return r.Value.ConvertTo(fraction, RoundingMode.HalfUp);
        }
        var currency = _book.FindAccount(loan.PrimaryAccountId!.Value)?.Commodity ?? _book.DefaultCurrency;
        var posted = new List<Transaction>();
        foreach (var template in plan.Transactions)
        {
            var txn = _book.NewTransaction(currency, when, template.Description);
            try
            {
                foreach (var s in template.Splits)
                {
                    var account = _book.GetAccount(s.AccountId);
                    var value = s.DebitFormula is not null ? Amount(s.DebitFormula) : Amount(s.CreditFormula!).Negate();
                    if (value.IsZero) continue;
                    txn.AddSplit(account, value, s.Memo);
                }
                txn.Commit();
            }
            catch { if (txn.IsEditing) txn.Rollback(); throw; }
            posted.Add(txn);
        }
        if (_book.Collection<Loan>().Contains(loan.Id))
        {
            loan.LastPostedInstance = Math.Max(loan.LastPostedInstance, n);
            _book.Collection<Loan>().Update(loan);
        }
        return posted;
    }

    private int Fraction(Loan loan) =>
        (loan.PrimaryAccountId is { } id ? _book.FindAccount(id)?.Commodity : null)?.Fraction ?? _book.DefaultCurrency.Fraction;
}
