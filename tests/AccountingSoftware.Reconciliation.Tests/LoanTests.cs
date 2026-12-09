using AccountingSoftware.Core;
using static AccountingSoftware.Reconciliation.Tests.Fixture;

namespace AccountingSoftware.Reconciliation.Tests;

public class LoanTests
{
    private sealed class LoanFixture
    {
        public Fixture F { get; } = new();
        public Account Mortgage { get; }
        public Account Escrow { get; }
        public Account Taxes { get; }
        public Account Insurance { get; }
        public LoanAssistant Assistant { get; }

        public LoanFixture()
        {
            Mortgage = F.Book.CreateAccount("Mortgage", AccountType.Liability, parent: F.Liabilities);
            Escrow = F.Book.CreateAccount("Escrow", AccountType.Asset, parent: F.Assets);
            Taxes = F.Book.CreateAccount("Property Tax", AccountType.Expense, parent: F.Expenses);
            Insurance = F.Book.CreateAccount("Home Insurance", AccountType.Expense, parent: F.Expenses);
            Assistant = new LoanAssistant(F.Book);
        }

        public Loan Standard()
        {
            var loan = Assistant.NewLoan();
            loan.PrimaryAccountId = Mortgage.Id;
            loan.Principal = R("100000");
            loan.InterestRate = R("6");
            loan.StartDate = D(2026, 7, 1);
            loan.NumPeriods = 30;
            loan.PeriodSize = LoanPeriodSize.Years;
            loan.RepayFromAccountId = F.Bank.Id;
            loan.RepayInterestAccountId = F.Interest.Id;
            return loan;
        }
    }

    [Fact]
    public void New_loan_has_the_assistant_defaults()
    {
        var x = new LoanFixture();
        var loan = x.Assistant.NewLoan();
        Assert.Equal("Loan", loan.RepaymentMemo);
        Assert.Equal(D(2026, 6, 15), loan.StartDate);
        Assert.Equal(PeriodRecurrence.Monthly, loan.RepaymentSchedule);
        Assert.Equal(new[] { "Taxes", "Insurance", "PMI", "Other Expense" }, loan.Options.Select(o => o.Name).ToArray());
        Assert.Equal(new[] { "Tax Payment", "Insurance Payment", "PMI Payment", "Miscellaneous Payment" }, loan.Options.Select(o => o.TxnMemo).ToArray());
        Assert.Equal(new[] { true, true, true, false }, loan.Options.Select(o => o.ThroughEscrow).ToArray());
        Assert.All(loan.Options, o => { Assert.False(o.Enabled); Assert.True(o.Amount.IsZero); });
    }

    [Fact]
    public void Validation_lists_what_is_missing()
    {
        var x = new LoanFixture();
        var loan = x.Assistant.NewLoan();
        var errors = x.Assistant.Validate(loan);
        Assert.Contains(errors, e => e.Contains("loan account"));
        Assert.Contains(errors, e => e.Contains("loan amount"));
        Assert.Contains(errors, e => e.Contains("\"from\""));
        Assert.Contains(errors, e => e.Contains("\"interest\""));
        Assert.Throws<AccountingException>(() => x.Assistant.Save(loan));
        Assert.Throws<AccountingException>(() => x.Assistant.BuildPlans(loan));

        loan = x.Standard();
        Assert.Empty(x.Assistant.Validate(loan));
        loan.UseEscrow = true;
        Assert.Contains(x.Assistant.Validate(loan), e => e.Contains("escrow"));
        loan.UseEscrow = false;
        loan.Options[0].Enabled = true;
        var optionErrors = x.Assistant.Validate(loan);
        Assert.Contains(optionErrors, e => e.Contains("'Taxes' must be positive"));
        Assert.Contains(optionErrors, e => e.Contains("paid through escrow"));
        loan.MonthsRemaining = 500;
        Assert.Contains(x.Assistant.Validate(loan), e => e.Contains("months remaining"));
    }

    [Fact]
    public void Formulas_follow_the_rate_type()
    {
        var x = new LoanFixture();
        var loan = x.Standard();
        var f = LoanAssistant.GetFormulas(loan);
        Assert.Equal("pmt( 0.06000 / 12 : 360 : 100000.00 : 0 : 0 )", f.Payment);
        Assert.Equal("ppmt( 0.06000 / 12 : i : 360 : 100000.00 : 0 : 0 )", f.Principal);
        Assert.Equal("ipmt( 0.06000 / 12 : i : 360 : 100000.00 : 0 : 0 )", f.Interest);
        Assert.Equal(360, LoanAssistant.TotalPayments(loan));
        Assert.Equal(0.005, LoanAssistant.PeriodRate(loan), 12);

        loan.RateType = LoanRateType.AprDaily;
        double expected = Math.Pow(1 + 0.06 / 365, 365.0 / 12) - 1;
        Assert.Equal(expected, LoanAssistant.PeriodRate(loan), 12);
        Assert.StartsWith("pmt( 0.005", LoanAssistant.GetFormulas(loan).Payment);
        Assert.DoesNotContain("/", LoanAssistant.GetFormulas(loan).Payment);
        loan.RateType = LoanRateType.AprMonthly;
        Assert.Equal(0.005, LoanAssistant.PeriodRate(loan), 12);
        loan.RateType = LoanRateType.AprAnnually;
        Assert.Equal(Math.Pow(1.06, 1.0 / 12) - 1, LoanAssistant.PeriodRate(loan), 12);

        // quarterly payments over 18 months: floor(18 * 4 / 12) = 6 payments
        loan.RateType = LoanRateType.Simple;
        loan.RepaymentSchedule = PeriodRecurrence.Quarterly;
        loan.NumPeriods = 18;
        loan.PeriodSize = LoanPeriodSize.Months;
        Assert.Equal(6, LoanAssistant.TotalPayments(loan));
        Assert.Equal("pmt( 0.06000 / 4 : 6 : 100000.00 : 0 : 0 )", LoanAssistant.GetFormulas(loan).Payment);
        // a one-month loan paid yearly still has one payment
        loan.RepaymentSchedule = PeriodRecurrence.Yearly;
        loan.NumPeriods = 1;
        Assert.Equal(1, LoanAssistant.TotalPayments(loan));
    }

    [Fact]
    public void Payments_split_into_principal_and_interest()
    {
        var x = new LoanFixture();
        var loan = x.Standard();
        var (pay, princ, interest) = x.Assistant.ComputePayment(loan, 1);
        Assert.Equal(R("599.55"), pay);
        Assert.Equal(R("500.00"), interest);
        Assert.Equal(R("99.55"), princ);
        var last = x.Assistant.ComputePayment(loan, 360);
        Assert.Equal(R("599.78"), last.Payment);      // trued up: 360 x 599.55 leaves 0.23 unpaid
        Assert.True(last.Interest < R("3.00"));
        Assert.Equal(last.Payment, last.Principal + last.Interest);
    }

    [Fact]
    public void Preview_lists_the_remaining_payments()
    {
        var x = new LoanFixture();
        var loan = x.Standard();
        loan.NumPeriods = 2;
        loan.RepaymentStartDate = D(2026, 8, 1);

        var rows = x.Assistant.Preview(loan);

        Assert.Equal(24, rows.Count);
        Assert.Equal(D(2026, 8, 1), rows[0].Date);
        Assert.Equal(D(2028, 7, 1), rows[^1].Date);
        Assert.Equal(1, rows[0].Instance);
        Assert.Equal(24, rows[^1].Instance);
        Assert.Equal(R("500.00"), rows[0].Interest);
        Assert.All(rows, r => { Assert.Equal(r.Payment, r.Principal + r.Interest); Assert.Empty(r.Options); Assert.Equal(r.Payment, r.Total); });
        // the principal parts add up to the loan (within the rounding of 24 payments)
        var paid = rows.Aggregate(Rational.Zero, (a, r) => a + r.Principal);
        Assert.InRange((paid - R("100000")).Abs().ToDecimal(), 0m, 0.24m);

        // a loan that has been running: 6 months remaining of 24
        loan.MonthsRemaining = 6;
        loan.RepaymentStartDate = D(2026, 7, 1);
        var tail = x.Assistant.Preview(loan);
        Assert.Equal(6, tail.Count);
        Assert.Equal(19, tail[0].Instance);
        Assert.Equal(19, LoanAssistant.FirstInstance(loan));
        Assert.Equal(6, LoanAssistant.RemainingPayments(loan));
        Assert.True(tail[0].Interest < rows[0].Interest);
    }

    [Fact]
    public void Preview_includes_repayment_options()
    {
        var x = new LoanFixture();
        var loan = x.Standard();
        loan.NumPeriods = 1;
        var tax = loan.Options[0];
        tax.Enabled = true; tax.ThroughEscrow = false; tax.Amount = R("150"); tax.ToAccountId = x.Taxes.Id;
        var ins = loan.Options[1];
        ins.Enabled = true; ins.ThroughEscrow = false; ins.Amount = R("600"); ins.ToAccountId = x.Insurance.Id;
        ins.Schedule = new PeriodRecurrence(PeriodUnit.Month, 6); ins.StartDate = D(2026, 7, 15);

        var rows = x.Assistant.Preview(loan);

        Assert.Equal(14, rows.Count);                                       // 12 payments + 2 insurance dates
        var payment = rows.First(r => r.Date == D(2026, 7, 1));
        Assert.Equal(R("150"), payment.Options["Taxes"]);
        Assert.False(payment.Options.ContainsKey("Insurance"));
        Assert.Equal(payment.Payment + R("150"), payment.Total);
        var insurance = rows.First(r => r.Date == D(2026, 7, 15));
        Assert.Equal(0, insurance.Instance);
        Assert.Equal(R("0"), insurance.Payment);
        Assert.Equal(R("600"), insurance.Options["Insurance"]);
        Assert.Contains(rows, r => r.Date == D(2027, 1, 15));
    }

    [Fact]
    public void Plan_without_escrow_is_one_scheduled_transaction()
    {
        var x = new LoanFixture();
        var loan = x.Standard();
        loan.RepaymentMemo = "Home loan";
        loan.RepaymentStartDate = D(2026, 8, 1);
        loan.MonthsRemaining = 300;

        var plan = Assert.Single(x.Assistant.BuildPlans(loan));

        Assert.Equal("Home loan", plan.Name);
        Assert.Equal(PeriodRecurrence.Monthly, plan.Recurrence);
        Assert.Equal(D(2026, 7, 1), plan.StartDate);
        Assert.Equal(D(2026, 7, 1), plan.LastOccurrence);                    // repayment start minus one month
        Assert.Equal(D(2026, 8, 1).AddMonths(299), plan.EndDate);
        Assert.Equal(61, plan.InstanceCounter);                              // 360 - 300 + 1
        Assert.Equal(300, plan.RemainingOccurrences);
        var txn = Assert.Single(plan.Transactions);
        Assert.Equal("Home loan - Payment", txn.Description);
        Assert.Equal(3, txn.Splits.Count);
        var f = LoanAssistant.GetFormulas(loan);
        Assert.Equal(new LoanTemplateSplit(x.F.Bank.Id, "Home loan - Payment", null, f.Payment), txn.Splits[0]);
        Assert.Equal(new LoanTemplateSplit(x.Mortgage.Id, "Home loan - Principal", f.Principal, null), txn.Splits[1]);
        Assert.Equal(new LoanTemplateSplit(x.F.Interest.Id, "Home loan - Interest", f.Interest, null), txn.Splits[2]);
    }

    [Fact]
    public void Plan_with_escrow_and_options()
    {
        var x = new LoanFixture();
        var loan = x.Standard();
        loan.UseEscrow = true;
        loan.EscrowAccountId = x.Escrow.Id;
        var tax = loan.Options[0];
        tax.Enabled = true; tax.Amount = R("150"); tax.ToAccountId = x.Taxes.Id;         // through escrow, with the payment
        var ins = loan.Options[1];
        ins.Enabled = true; ins.Amount = R("600"); ins.ToAccountId = x.Insurance.Id;
        ins.Schedule = PeriodRecurrence.Yearly;                                           // own schedule

        var plans = x.Assistant.BuildPlans(loan);

        Assert.Equal(2, plans.Count);
        var main = plans[0];
        Assert.Equal(2, main.Transactions.Count);
        var f = LoanAssistant.GetFormulas(loan);
        var escrowPayment = main.Transactions[0];
        Assert.Equal("Loan - Escrow Payment", escrowPayment.Description);
        Assert.Equal(new LoanTemplateSplit(x.F.Bank.Id, "Loan - Escrow Payment", null, f.Payment + " + 150.00"), escrowPayment.Splits[0]);
        Assert.Equal(new LoanTemplateSplit(x.Escrow.Id, "Loan - Escrow Payment", f.Payment + " + 150.00", null), escrowPayment.Splits[1]);
        var payment = main.Transactions[1];
        Assert.Equal("Loan - Payment", payment.Description);
        Assert.Equal(x.Escrow.Id, payment.Splits[0].AccountId);
        Assert.Equal(f.Payment, payment.Splits[0].CreditFormula);
        Assert.Contains(new LoanTemplateSplit(x.Escrow.Id, "Tax Payment", null, "150.00"), payment.Splits);
        Assert.Contains(new LoanTemplateSplit(x.Taxes.Id, "Tax Payment", "150.00", null), payment.Splits);

        var insurance = plans[1];
        Assert.Equal("Loan - Insurance", insurance.Name);
        Assert.Equal(PeriodRecurrence.Yearly, insurance.Recurrence);
        Assert.Equal(30, insurance.RemainingOccurrences);
        Assert.Equal(x.Escrow.Id, insurance.Transactions[0].Splits[0].AccountId);
        Assert.Equal(x.Insurance.Id, insurance.Transactions[0].Splits[1].AccountId);
    }

    [Fact]
    public void Posting_payments_records_balanced_transactions_and_advances_the_loan()
    {
        var x = new LoanFixture();
        var loan = x.Standard();
        OpeningBalances.Post(x.Mortgage, R("100000"), D(2026, 7, 1));
        x.Assistant.Save(loan);
        Assert.Equal("Loan", loan.Name);
        Assert.Single(x.Assistant.Loans);

        var first = Assert.Single(x.Assistant.PostPayment(loan));
        Assert.Equal(D(2026, 7, 1), first.PostedDate);
        Assert.Equal("Loan - Payment", first.Description);
        Assert.True(first.IsBalanced);
        Assert.Equal(R("-599.55"), first.FindSplit(x.F.Bank)!.Amount);
        Assert.Equal(R("99.55"), first.FindSplit(x.Mortgage)!.Amount);
        Assert.Equal(R("500.00"), first.FindSplit(x.F.Interest)!.Amount);
        Assert.Equal("Loan - Principal", first.FindSplit(x.Mortgage)!.Memo);
        Assert.Equal(1, loan.LastPostedInstance);

        var second = Assert.Single(x.Assistant.PostPayment(loan));
        Assert.Equal(D(2026, 8, 1), second.PostedDate);
        Assert.Equal(2, loan.LastPostedInstance);
        Assert.Equal(R("499.50"), second.FindSplit(x.F.Interest)!.Amount);
        Assert.Equal(R("-99800.40"), x.Mortgage.Balance);
        Assert.DoesNotContain(x.F.Book.Accounts, a => a.Name.StartsWith("Imbalance"));

        var explicitOne = x.Assistant.PostPayment(loan, 10, D(2027, 4, 3));
        Assert.Equal(D(2027, 4, 3), explicitOne[0].PostedDate);
        Assert.Equal(10, loan.LastPostedInstance);
        Assert.Throws<AccountingException>(() => x.Assistant.PostPayment(loan, 361));
    }

    [Fact]
    public void Posting_with_escrow_creates_two_transactions()
    {
        var x = new LoanFixture();
        var loan = x.Standard();
        loan.UseEscrow = true;
        loan.EscrowAccountId = x.Escrow.Id;
        var tax = loan.Options[0];
        tax.Enabled = true; tax.Amount = R("150"); tax.ToAccountId = x.Taxes.Id;

        var posted = x.Assistant.PostPayment(loan, 1);

        Assert.Equal(2, posted.Count);
        Assert.All(posted, t => Assert.True(t.IsBalanced));
        Assert.Equal(R("-749.55"), x.F.Bank.Balance);
        Assert.Equal(R("0"), x.Escrow.Balance);
        Assert.Equal(R("150"), x.Taxes.Balance);
        Assert.Equal(R("99.55"), x.Mortgage.Balance);
        Assert.Equal(R("500"), x.F.Interest.Balance);
    }

    [Fact]
    public void Loans_follow_account_merges_and_removals()
    {
        var x = new LoanFixture();
        var loan = x.Standard();
        x.Assistant.Save(loan);

        x.F.Book.DeleteAccount(x.F.Interest);

        Assert.Null(loan.RepayInterestAccountId);
        Assert.Contains(x.Assistant.Validate(loan), e => e.Contains("\"interest\""));
        Assert.True(x.Assistant.Remove(loan));
        Assert.Empty(x.Assistant.Loans);
    }

    /// <summary>Regression (docs/ui-engine-issues/Banking.md): option amounts were written with two decimals whatever the commodity.</summary>
    [Fact]
    public void Plan_writes_option_amounts_with_the_decimals_of_the_loan_commodity()
    {
        var x = new LoanFixture();
        var dinar = x.F.Book.Commodities.Currency("BHD");                                  // three decimals
        Assert.Equal(1000, dinar.Fraction);
        var loanAccount = x.F.Book.CreateAccount("Dinar loan", AccountType.Liability, dinar, x.F.Liabilities);
        var bank = x.F.Book.CreateAccount("Dinar bank", AccountType.Bank, dinar, x.F.Assets);
        var interest = x.F.Book.CreateAccount("Dinar interest", AccountType.Expense, dinar, x.F.Expenses);
        var fees = x.F.Book.CreateAccount("Dinar fees", AccountType.Expense, dinar, x.F.Expenses);
        var loan = x.Standard();
        loan.PrimaryAccountId = loanAccount.Id;
        loan.RepayFromAccountId = bank.Id;
        loan.RepayInterestAccountId = interest.Id;
        var other = loan.Options[3];                                                       // "Other Expense", not through escrow
        other.Enabled = true; other.Amount = R("1.234"); other.ToAccountId = fees.Id;

        Assert.Equal(R("1.234"), x.Assistant.Preview(loan)[0].Options["Other Expense"]);
        var txn = Assert.Single(Assert.Single(x.Assistant.BuildPlans(loan)).Transactions);
        Assert.Contains(new LoanTemplateSplit(bank.Id, "Miscellaneous Payment", null, "1.234"), txn.Splits);
        Assert.Contains(new LoanTemplateSplit(fees.Id, "Miscellaneous Payment", "1.234", null), txn.Splits);

        x.Assistant.Save(loan);
        var posted = Assert.Single(x.Assistant.PostPayment(loan, 1));
        Assert.True(posted.IsBalanced);
        Assert.Equal(R("1.234"), posted.FindSplit(fees)!.Amount);

        // a currency without decimals gets whole amounts
        var yen = x.F.Book.Commodities.Currency("JPY");
        var yenLoan = x.Standard();
        yenLoan.PrimaryAccountId = x.F.Book.CreateAccount("Yen loan", AccountType.Liability, yen, x.F.Liabilities).Id;
        var yenOther = yenLoan.Options[3];
        yenOther.Enabled = true; yenOther.Amount = R("500"); yenOther.ToAccountId = x.Taxes.Id;
        Assert.Contains(Assert.Single(Assert.Single(x.Assistant.BuildPlans(yenLoan)).Transactions).Splits, sp => sp.DebitFormula == "500");
    }
}
