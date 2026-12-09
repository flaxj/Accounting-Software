using AccountingSoftware.Core;
using static AccountingSoftware.Reconciliation.Tests.Fixture;

namespace AccountingSoftware.Reconciliation.Tests;

public class FinancialCalculatorTests
{
    [Fact]
    public void Defaults_compute_the_future_value()
    {
        var c = new FinancialCalculator();
        Assert.Null(c.FutureValue);
        double fv = c.Calculate(TvmVariable.FutureValue);
        Assert.Equal(-11334.39, fv, 1);
        Assert.Equal(fv, c.FutureValue);
        Assert.Equal(-4800.0, c.TotalPayments);
    }

    [Theory]
    [InlineData(12, 12, true, false)]
    [InlineData(12, 12, true, true)]
    [InlineData(4, 12, true, false)]
    [InlineData(365, 12, true, false)]
    [InlineData(12, 12, false, false)]
    [InlineData(12, 52, true, true)]
    public void Each_variable_can_be_solved_from_the_other_four(int cf, int pf, bool discrete, bool begin)
    {
        const double n = 60, rate = 6.5, pv = 20000, pmt = -350;
        double fv = FinancialMath.FutureValue(n, rate, pv, pmt, cf, pf, discrete, begin);

        Assert.Equal(pv, FinancialMath.PresentValue(n, rate, pmt, fv, cf, pf, discrete, begin), 6);
        Assert.Equal(pmt, FinancialMath.Payment(n, rate, pv, fv, cf, pf, discrete, begin), 6);
        Assert.Equal(n, FinancialMath.Periods(rate, pv, pmt, fv, cf, pf, discrete, begin), 6);
        Assert.Equal(rate, FinancialMath.Rate(n, pv, pmt, fv, cf, pf, discrete, begin), 6);
    }

    [Fact]
    public void Effective_rate_formulas()
    {
        Assert.Equal(0.005, FinancialMath.EffectiveRate(6, 12, 12, true), 12);
        Assert.Equal(Math.Pow(1 + 0.06 / 4, 4.0 / 12) - 1, FinancialMath.EffectiveRate(6, 4, 12, true), 12);
        Assert.Equal(Math.Exp(0.06 / 12) - 1, FinancialMath.EffectiveRate(6, 12, 12, false), 12);
        Assert.Equal(6.0, FinancialMath.NominalRate(FinancialMath.EffectiveRate(6, 4, 12, true), 4, 12, true), 9);
        Assert.Equal(6.0, FinancialMath.NominalRate(FinancialMath.EffectiveRate(6, 12, 12, false), 12, 12, false), 9);
    }

    [Fact]
    public void Calculator_solves_a_mortgage_payment_and_rounds_to_precision()
    {
        var c = new FinancialCalculator { Periods = 360, Rate = 6, PresentValue = 100000, Payment = null, FutureValue = 0 };
        Assert.Equal(-599.55, c.Calculate(TvmVariable.Payment));
        Assert.Equal(-599.55, c.Payment);

        c.Periods = null;
        Assert.Equal(360, c.Calculate(TvmVariable.Periods));

        c.Rate = null;
        Assert.Equal(6.0, c.Calculate(TvmVariable.Rate), 3);

        c.Precision = 0;
        c.PresentValue = null;
        Assert.Equal(100000, c.Calculate(TvmVariable.PresentValue), 0);
    }

    [Fact]
    public void Rate_without_payments_uses_the_closed_form()
    {
        // 1000 growing to 2000 in 10 years, annual compounding
        double rate = FinancialMath.Rate(10, -1000, 0, 2000, 1, 1, true, false);
        Assert.Equal(100 * (Math.Pow(2, 0.1) - 1), rate, 9);
    }

    [Fact]
    public void Periods_is_zero_when_there_is_no_solution()
    {
        Assert.Equal(0, FinancialMath.Periods(5, 1000, 0, 1000, 12, 12, true, false));
    }

    [Fact]
    public void Validation_messages()
    {
        var c = new FinancialCalculator { FutureValue = null, Payment = null };
        var ex = Assert.Throws<AccountingException>(() => c.Calculate(TvmVariable.FutureValue));
        Assert.Equal(ErrorCode.InvalidArgument, ex.Code);
        Assert.Contains("only calculate one value at a time", ex.Message);

        c = new FinancialCalculator { Rate = 0, FutureValue = 0 };
        Assert.Contains("The interest rate cannot be zero.", c.Validate(TvmVariable.Payment));
        Assert.Empty(c.Validate(TvmVariable.Rate));

        c = new FinancialCalculator { Periods = 0 };
        Assert.Contains("The number of payments cannot be zero.", c.Validate(TvmVariable.FutureValue));
        c.Periods = -3;
        Assert.Contains("The number of payments cannot be negative.", c.Validate(TvmVariable.FutureValue));
        c.FutureValue = 1;
        Assert.Empty(c.Validate(TvmVariable.Periods));
    }

    [Fact]
    public void Rate_iteration_is_capped()
    {
        // no rate makes a positive pv, positive payments and a positive fv balance
        Assert.Throws<AccountingException>(() => FinancialMath.Rate(12, 1000, 100, 5000, 12, 12, true, false));
    }

    [Fact]
    public void Loan_functions_match_the_definitions()
    {
        double rate = 0.06 / 12;
        Assert.Equal(599.5505, FinancialMath.Pmt(rate, 360, 100000), 4);
        Assert.Equal(500.0, FinancialMath.IPmt(rate, 1, 360, 100000), 9);
        Assert.Equal(99.5505, FinancialMath.PPmt(rate, 1, 360, 100000), 4);
        // interest falls, principal rises, the sum stays the payment
        Assert.True(FinancialMath.IPmt(rate, 200, 360, 100000) < FinancialMath.IPmt(rate, 100, 360, 100000));
        Assert.Equal(FinancialMath.Pmt(rate, 360, 100000),
            FinancialMath.IPmt(rate, 200, 360, 100000) + FinancialMath.PPmt(rate, 200, 360, 100000), 9);
        // the period is clamped to the number of periods
        Assert.Equal(FinancialMath.IPmt(rate, 360, 360, 100000), FinancialMath.IPmt(rate, 999, 360, 100000), 12);
        // payment at the beginning of the period is smaller
        Assert.Equal(FinancialMath.Pmt(rate, 360, 100000) / (1 + rate), FinancialMath.Pmt(rate, 360, 100000, 0, 1), 9);
        // zero rate degenerates to straight-line
        Assert.Equal(100.0, FinancialMath.Pmt(0, 12, 1200), 12);
        Assert.Equal(0.0, FinancialMath.IPmt(0, 3, 12, 1200), 12);
    }

    [Fact]
    public void Amortization_schedule_pays_the_loan_off_exactly()
    {
        var s = Amortization.Build(R("100000"), 6, 360, firstPayment: D(2026, 7, 1));

        Assert.Equal(360, s.Rows.Count);
        var first = s.Rows[0];
        Assert.Equal(R("599.55"), first.Payment);
        Assert.Equal(R("500.00"), first.Interest);
        Assert.Equal(R("99.55"), first.Principal);
        Assert.Equal(R("99900.45"), first.Balance);
        Assert.Equal(D(2026, 7, 1), first.Date);
        Assert.Equal(D(2026, 8, 1), s.Rows[1].Date);
        Assert.Equal(D(2056, 6, 1), s.Rows[^1].Date);
        Assert.Equal(R("0"), s.Rows[^1].Balance);
        Assert.Equal(R("100000"), s.Rows.Aggregate(Rational.Zero, (a, r) => a + r.Principal));
        Assert.Equal(s.TotalPayments, s.Rows.Aggregate(Rational.Zero, (a, r) => a + r.Payment));
        Assert.Equal(s.TotalInterest, s.TotalPayments - R("100000"));
        Assert.All(s.Rows, r => Assert.Equal(r.Payment, r.Interest + r.Principal));
        Assert.InRange(s.Rows[^1].Payment.ToDecimal(), 590m, 610m);
    }

    [Fact]
    public void Amortization_handles_zero_rate_fixed_payment_and_beginning_of_period()
    {
        var zero = Amortization.Build(R("1200"), 0, 12);
        Assert.All(zero.Rows, r => Assert.Equal(R("100"), r.Payment));
        Assert.Equal(R("0"), zero.TotalInterest);

        var over = Amortization.Build(R("1000"), 12, 12, payment: R("400"));
        Assert.Equal(3, over.Rows.Count);                          // paid off early
        Assert.Equal(R("0"), over.Rows[^1].Balance);
        Assert.True(over.Rows[^1].Payment < R("400"));

        var begin = Amortization.Build(R("1000"), 12, 12, beginningOfPeriod: true);
        Assert.Equal(R("0"), begin.Rows[0].Interest);
        Assert.Equal(R("0"), begin.Rows[^1].Balance);

        var weekly = Amortization.Build(R("520"), 5, 52, 52, 52, firstPayment: D(2026, 1, 5));
        Assert.Equal(D(2026, 1, 12), weekly.Rows[1].Date);

        Assert.Throws<AccountingException>(() => Amortization.Build(R("0"), 5, 12));
        Assert.Throws<AccountingException>(() => Amortization.Build(R("10"), 5, 0));
    }

    [Fact]
    public void Calculator_builds_a_schedule_from_its_values()
    {
        var c = new FinancialCalculator { Periods = 24, Rate = 9, PresentValue = 5000, Payment = null, FutureValue = 0 };
        c.Calculate(TvmVariable.Payment);
        var s = c.Amortize(D(2026, 1, 31));
        Assert.Equal(24, s.Rows.Count);
        Assert.Equal(Rational.FromDouble(-c.Payment!.Value, 100), s.Rows[0].Payment);
        Assert.Equal(R("0"), s.Rows[^1].Balance);
        Assert.Equal(D(2026, 2, 28), s.Rows[1].Date);
    }

    [Fact]
    public void Frequencies_offered()
    {
        Assert.Equal(new[] { 1, 2, 3, 4, 6, 12, 24, 26, 52, 360, 365 }, FinancialFrequency.All.Select(f => f.PerYear).ToArray());
    }
}
