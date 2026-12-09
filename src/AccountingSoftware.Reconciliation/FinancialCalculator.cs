using AccountingSoftware.Core;

namespace AccountingSoftware.Reconciliation;

/// <summary>
/// Time-value-of-money formulas. These are inherently floating point (powers and logarithms); results are turned
/// into exact <see cref="Rational"/> money only when they are rounded for posting.
/// Sign convention: money received is positive, money paid is negative. Rates are nominal annual percentages.
/// </summary>
public static class FinancialMath
{
    /// <summary>Iteration cap for <see cref="Rate"/>.</summary>
    public const int MaxRateIterations = 200;

    /// <summary>Effective interest rate per payment period.</summary>
    /// <param name="nominalPct">Nominal annual rate in percent.</param>
    /// <param name="cf">Compounding periods per year.</param>
    /// <param name="pf">Payment periods per year.</param>
    /// <param name="discrete">Discrete compounding; false = continuous.</param>
    public static double EffectiveRate(double nominalPct, int cf, int pf, bool discrete)
    {
        double ir = nominalPct / 100.0;
        if (!discrete) return Math.Exp(ir / pf) - 1.0;
        if (cf == pf) return ir / cf;
        return Math.Pow(1.0 + ir / cf, (double)cf / pf) - 1.0;
    }

    /// <summary>Nominal annual rate in percent from an effective per-payment-period rate (inverse of <see cref="EffectiveRate"/>).</summary>
    public static double NominalRate(double effective, int cf, int pf, bool discrete)
    {
        if (!discrete) return 100.0 * Math.Log(Math.Pow(1.0 + effective, pf));
        if (cf == pf) return 100.0 * cf * effective;
        return 100.0 * cf * (Math.Pow(1.0 + effective, (double)pf / cf) - 1.0);
    }

    private static double A(double i, double n) => Math.Pow(1.0 + i, n) - 1.0;
    private static double B(double i, bool begin) => (1.0 + (begin ? i : 0.0)) / i;

    /// <summary>Number of payment periods (unrounded; 0 when no positive solution exists).</summary>
    public static double Periods(double ratePct, double pv, double pmt, double fv, int cf, int pf, bool discrete, bool begin)
    {
        double i = EffectiveRate(ratePct, cf, pf, discrete);
        double c = pmt * B(i, begin);
        double ratio = (c - fv) / (c + pv);
        return ratio > 0.0 ? Math.Log(ratio) / Math.Log(1.0 + i) : 0.0;
    }

    /// <summary>Present value.</summary>
    public static double PresentValue(double n, double ratePct, double pmt, double fv, int cf, int pf, bool discrete, bool begin)
    {
        double i = EffectiveRate(ratePct, cf, pf, discrete);
        double a = A(i, n), c = pmt * B(i, begin);
        return -(fv + a * c) / (a + 1.0);
    }

    /// <summary>Periodic payment.</summary>
    public static double Payment(double n, double ratePct, double pv, double fv, int cf, int pf, bool discrete, bool begin)
    {
        double i = EffectiveRate(ratePct, cf, pf, discrete);
        double a = A(i, n), b = B(i, begin);
        return -(fv + pv * (a + 1.0)) / (a * b);
    }

    /// <summary>Future value.</summary>
    public static double FutureValue(double n, double ratePct, double pv, double pmt, int cf, int pf, bool discrete, bool begin)
    {
        double i = EffectiveRate(ratePct, cf, pf, discrete);
        double a = A(i, n), c = pmt * B(i, begin);
        return -(pv + a * (pv + c));
    }

    /// <summary>
    /// Nominal annual interest rate in percent, solved by Newton iteration (closed form when there is no payment).
    /// The iteration stops at a relative step below 1e-10 and is capped at <see cref="MaxRateIterations"/> steps.
    /// </summary>
    /// <exception cref="AccountingException">The iteration does not converge (<see cref="ErrorCode.General"/>).</exception>
    public static double Rate(double n, double pv, double pmt, double fv, int cf, int pf, bool discrete, bool begin)
    {
        double i;
        if (pmt == 0.0)
        {
            i = Math.Pow(Math.Abs(fv) / Math.Abs(pv), 1.0 / n) - 1.0;
        }
        else
        {
            if (pmt * fv < 0.0)
            {
                double a = pv != 0.0 ? -1.0 : 1.0;
                i = Math.Abs((fv + a * n * pmt) / (3.0 * ((n - 1.0) * (n - 1.0) * pmt + pv - fv)));
            }
            else if (pv * pmt < 0.0)
            {
                i = Math.Abs((n * pmt + pv + fv) / (n * pv));
            }
            else
            {
                double a = Math.Abs(pmt / (Math.Abs(pv) + Math.Abs(fv)));
                i = a + 1.0 / (a * n * n * n);
            }
            bool converged = false;
            for (int k = 0; k < MaxRateIterations; k++)
            {
                double a = A(i, n), b = B(i, begin), c = pmt * b;
                double f = a * (pv + c) + pv + fv;
                double df = n * (pv + c) * (a + 1.0) / (1.0 + i) - a * c / i;
                double step = f / df;
                i -= step;
                if (double.IsNaN(i) || double.IsInfinity(i)) break;
                if (Math.Abs(step) <= 1e-10 * Math.Abs(i)) { converged = true; break; }
            }
            if (!converged) throw new AccountingException(ErrorCode.General, "The interest rate could not be determined from these values.");
        }
        if (double.IsNaN(i) || double.IsInfinity(i)) throw new AccountingException(ErrorCode.General, "The interest rate could not be determined from these values.");
        return NominalRate(i, cf, pf, discrete);
    }

    // ------------------------------------------------------------------ spreadsheet-style loan functions

    private static double CalcPmt(double rate, double nper, double pv, double fv, int type)
    {
        if (rate == 0.0) return nper == 0.0 ? 0.0 : (-pv - fv) / nper;
        double pvif = Math.Pow(1.0 + rate, nper);
        double fvifa = (pvif - 1.0) / rate;
        return (-pv * pvif - fv) / (fvifa * (1.0 + rate * type));
    }

    /// <summary>Loan payment per period for a per-period <paramref name="rate"/> (fraction, not percent). Positive for a positive principal.</summary>
    /// <param name="rate">Interest rate per period (0.005 = 0.5 %).</param>
    /// <param name="nper">Number of periods.</param>
    /// <param name="pv">Principal.</param>
    /// <param name="fv">Balance left after the last payment.</param>
    /// <param name="type">0 = payment at the end of the period, 1 = at the beginning.</param>
    public static double Pmt(double rate, double nper, double pv, double fv = 0, int type = 0) => -CalcPmt(rate, nper, pv, fv, type);

    /// <summary>Interest part of the payment of period <paramref name="per"/> (1-based; clamped to <paramref name="nper"/>).</summary>
    public static double IPmt(double rate, double per, double nper, double pv, double fv = 0, int type = 0)
    {
        double k = Math.Min(per, nper) - 1.0;
        if (rate == 0.0) return 0.0;
        double calc = CalcPmt(rate, nper, pv, fv, type);
        double growth = Math.Pow(1.0 + rate, k);
        double principalAt = pv * growth + calc * (growth - 1.0) / rate;
        return rate * principalAt;
    }

    /// <summary>Principal part of the payment of period <paramref name="per"/>: payment minus interest.</summary>
    public static double PPmt(double rate, double per, double nper, double pv, double fv = 0, int type = 0) =>
        Pmt(rate, nper, pv, fv, type) - IPmt(rate, per, nper, pv, fv, type);
}

/// <summary>The quantity a <see cref="FinancialCalculator"/> solves for.</summary>
public enum TvmVariable
{
    /// <summary>Number of payment periods.</summary>
    Periods,
    /// <summary>Nominal annual interest rate in percent.</summary>
    Rate,
    /// <summary>Present value.</summary>
    PresentValue,
    /// <summary>Periodic payment.</summary>
    Payment,
    /// <summary>Future value.</summary>
    FutureValue,
}

/// <summary>A compounding or payment frequency offered by the calculator.</summary>
/// <param name="Name">Display name.</param>
/// <param name="PerYear">Periods per year.</param>
public sealed record FinancialFrequency(string Name, int PerYear)
{
    /// <summary>The frequencies offered, in order.</summary>
    public static IReadOnlyList<FinancialFrequency> All { get; } = new[]
    {
        new FinancialFrequency("Annual", 1), new FinancialFrequency("Semi-annual", 2), new FinancialFrequency("Tri-annual", 3),
        new FinancialFrequency("Quarterly", 4), new FinancialFrequency("Bi-monthly", 6), new FinancialFrequency("Monthly", 12),
        new FinancialFrequency("Semi-monthly", 24), new FinancialFrequency("Bi-weekly", 26), new FinancialFrequency("Weekly", 52),
        new FinancialFrequency("Daily (360)", 360), new FinancialFrequency("Daily (365)", 365),
    };
}

/// <summary>One line of an amortization schedule. Amounts are exact and rounded to the schedule's precision.</summary>
/// <param name="Period">1-based period number.</param>
/// <param name="Date">Payment date when the schedule was given a start date.</param>
/// <param name="Payment">Total payment of the period.</param>
/// <param name="Interest">Interest part.</param>
/// <param name="Principal">Principal part.</param>
/// <param name="Balance">Outstanding principal after the payment.</param>
public sealed record AmortizationRow(int Period, DateOnly? Date, Rational Payment, Rational Interest, Rational Principal, Rational Balance);

/// <summary>An amortization schedule with its totals.</summary>
/// <param name="Rows">One row per payment.</param>
/// <param name="TotalPayments">Sum of all payments.</param>
/// <param name="TotalInterest">Sum of all interest.</param>
public sealed record AmortizationSchedule(IReadOnlyList<AmortizationRow> Rows, Rational TotalPayments, Rational TotalInterest);

/// <summary>
/// The financial calculator: five quantities (periods, rate, present value, payment, future value), of which one
/// is computed from the other four. Set the known values, leave the target null (or not), call <see cref="Calculate"/>.
/// </summary>
public sealed class FinancialCalculator
{
    /// <summary>Number of payment periods (default 12).</summary>
    public double? Periods { get; set; } = 12;
    /// <summary>Nominal annual interest rate in percent (default 8.5).</summary>
    public double? Rate { get; set; } = 8.5;
    /// <summary>Present value (default 15000).</summary>
    public double? PresentValue { get; set; } = 15000;
    /// <summary>Periodic payment (default -400).</summary>
    public double? Payment { get; set; } = -400;
    /// <summary>Future value (default: unset, the usual target).</summary>
    public double? FutureValue { get; set; }
    /// <summary>Compounding periods per year (default 12).</summary>
    public int CompoundingFrequency { get; set; } = 12;
    /// <summary>Payment periods per year (default 12).</summary>
    public int PaymentFrequency { get; set; } = 12;
    /// <summary>Payments fall at the beginning of each period (default: end).</summary>
    public bool BeginningOfPeriod { get; set; }
    /// <summary>Discrete compounding (default); false = continuous.</summary>
    public bool DiscreteCompounding { get; set; } = true;
    /// <summary>Decimal places money results are rounded to (default 2).</summary>
    public int Precision { get; set; } = 2;

    /// <summary>Periods times payment (null while either is unset).</summary>
    public double? TotalPayments => Periods is { } n && Payment is { } p ? Round(n * p) : null;

    /// <summary>
    /// Checks that <paramref name="target"/> can be computed. Returns the problems (empty when fine).
    /// </summary>
    public IReadOnlyList<string> Validate(TvmVariable target)
    {
        var errors = new List<string>();
        bool missing = (target != TvmVariable.Periods && Periods is null) || (target != TvmVariable.Rate && Rate is null)
            || (target != TvmVariable.PresentValue && PresentValue is null) || (target != TvmVariable.Payment && Payment is null)
            || (target != TvmVariable.FutureValue && FutureValue is null);
        if (missing) errors.Add("This program can only calculate one value at a time. You must enter values for all but one quantity.");
        if (target != TvmVariable.Rate && Rate is { } r && r == 0.0) errors.Add("The interest rate cannot be zero.");
        if (target != TvmVariable.Periods && Periods is { } n)
        {
            if (n == 0.0) errors.Add("The number of payments cannot be zero.");
            else if (n < 0.0) errors.Add("The number of payments cannot be negative.");
        }
        if (CompoundingFrequency <= 0 || PaymentFrequency <= 0) errors.Add("The compounding and payment frequencies must be positive.");
        if (Precision is < 0 or > 12) errors.Add("The precision must be between 0 and 12 decimal places.");
        return errors;
    }

    /// <summary>
    /// Computes <paramref name="target"/> from the other four quantities, stores it in the matching property and
    /// returns it. Periods are rounded to a whole number; money results to <see cref="Precision"/>.
    /// </summary>
    /// <exception cref="AccountingException"><see cref="ErrorCode.InvalidArgument"/> with the first validation message.</exception>
    public double Calculate(TvmVariable target)
    {
        var errors = Validate(target);
        if (errors.Count > 0) throw new AccountingException(ErrorCode.InvalidArgument, errors[0]);
        int cf = CompoundingFrequency, pf = PaymentFrequency;
        bool disc = DiscreteCompounding, bep = BeginningOfPeriod;
        double result;
        switch (target)
        {
            case TvmVariable.Periods:
                result = Math.Round(FinancialMath.Periods(Rate!.Value, PresentValue!.Value, Payment!.Value, FutureValue!.Value, cf, pf, disc, bep), MidpointRounding.AwayFromZero);
                Periods = result;
                break;
            case TvmVariable.Rate:
                result = FinancialMath.Rate(Periods!.Value, PresentValue!.Value, Payment!.Value, FutureValue!.Value, cf, pf, disc, bep);
                Rate = result;
                break;
            case TvmVariable.PresentValue:
                result = Round(FinancialMath.PresentValue(Periods!.Value, Rate!.Value, Payment!.Value, FutureValue!.Value, cf, pf, disc, bep));
                PresentValue = result;
                break;
            case TvmVariable.Payment:
                result = Round(FinancialMath.Payment(Periods!.Value, Rate!.Value, PresentValue!.Value, FutureValue!.Value, cf, pf, disc, bep));
                Payment = result;
                break;
            default:
                result = Round(FinancialMath.FutureValue(Periods!.Value, Rate!.Value, PresentValue!.Value, Payment!.Value, cf, pf, disc, bep));
                FutureValue = result;
                break;
        }
        if (double.IsNaN(result) || double.IsInfinity(result))
            throw new AccountingException(ErrorCode.General, "The value could not be calculated from these inputs.");
        return result;
    }

    /// <summary>The amortization schedule for the calculator's current values (present value as principal).</summary>
    /// <param name="firstPayment">Date of the first payment; later dates follow the payment frequency. Null = no dates.</param>
    public AmortizationSchedule Amortize(DateOnly? firstPayment = null)
    {
        if (Periods is not { } n || Rate is not { } rate || PresentValue is not { } pv)
            throw new AccountingException(ErrorCode.InvalidArgument, "Periods, rate and present value are required for an amortization schedule.");
        Rational? payment = Payment is { } p ? Rational.FromDouble(Math.Abs(p), Pow10(Precision)) : null;
        return Amortization.Build(Rational.FromDouble(Math.Abs(pv), Pow10(Precision)), rate, (int)Math.Round(n), CompoundingFrequency, PaymentFrequency,
            DiscreteCompounding, BeginningOfPeriod, Precision, payment, firstPayment);
    }

    private double Round(double value) => Math.Round(value, Math.Clamp(Precision, 0, 12), MidpointRounding.AwayFromZero);
    internal static long Pow10(int places) { long p = 1; for (int i = 0; i < places; i++) p *= 10; return p; }
}

/// <summary>Amortization schedules with exact, rounded money.</summary>
public static class Amortization
{
    /// <summary>
    /// Builds the schedule of a fully amortizing loan. Interest of each period is the outstanding balance times the
    /// effective period rate, rounded half-up; the last payment is adjusted so the balance ends at exactly zero.
    /// </summary>
    /// <param name="principal">Amount borrowed (positive).</param>
    /// <param name="annualRatePct">Nominal annual rate in percent (0 allowed).</param>
    /// <param name="periods">Number of payments.</param>
    /// <param name="compoundingFrequency">Compounding periods per year.</param>
    /// <param name="paymentFrequency">Payments per year.</param>
    /// <param name="discrete">Discrete compounding; false = continuous.</param>
    /// <param name="beginningOfPeriod">Payments at the beginning of each period (the first payment then carries no interest).</param>
    /// <param name="precision">Decimal places of the money amounts.</param>
    /// <param name="payment">Fixed payment per period; null = the level payment that amortizes the loan.</param>
    /// <param name="firstPayment">Date of the first payment; null = rows carry no dates.</param>
    public static AmortizationSchedule Build(Rational principal, double annualRatePct, int periods, int compoundingFrequency = 12,
        int paymentFrequency = 12, bool discrete = true, bool beginningOfPeriod = false, int precision = 2, Rational? payment = null,
        DateOnly? firstPayment = null)
    {
        if (!principal.IsPositive) throw new AccountingException(ErrorCode.InvalidArgument, "The principal must be positive.");
        if (periods <= 0) throw new AccountingException(ErrorCode.InvalidArgument, "The number of payments must be positive.");
        if (compoundingFrequency <= 0 || paymentFrequency <= 0) throw new AccountingException(ErrorCode.InvalidArgument, "Frequencies must be positive.");
        if (precision is < 0 or > 12) throw new AccountingException(ErrorCode.InvalidArgument, "The precision must be between 0 and 12.");
        long den = FinancialCalculator.Pow10(precision);
        double i = FinancialMath.EffectiveRate(annualRatePct, compoundingFrequency, paymentFrequency, discrete);
        var rate = Rational.FromDouble(i, 1_000_000_000_000_000L);
        var balance = principal.ConvertTo(den, RoundingMode.HalfUp);
        Rational level = payment?.ConvertTo(den, RoundingMode.HalfUp)
            ?? Rational.FromDouble(FinancialMath.Pmt(i, periods, balance.ToDouble(), 0, beginningOfPeriod ? 1 : 0), den);
        if (!level.IsPositive) throw new AccountingException(ErrorCode.InvalidArgument, "The payment must be positive.");

        var rows = new List<AmortizationRow>(periods);
        Rational totalPaid = new(0, den), totalInterest = new(0, den);
        for (int k = 1; k <= periods && balance.IsPositive; k++)
        {
            Rational interest = beginningOfPeriod && k == 1 ? new Rational(0, den) : (balance * rate).ConvertTo(den, RoundingMode.HalfUp);
            Rational pay = level;
            Rational principalPart = pay - interest;
            if (k == periods || principalPart >= balance)
            {
                principalPart = balance;
                pay = balance + interest;
            }
            balance = (balance - principalPart).ConvertTo(den, RoundingMode.HalfUp);
            totalPaid += pay; totalInterest += interest;
            rows.Add(new AmortizationRow(k, firstPayment is { } first ? PaymentDate(first, k - 1, paymentFrequency) : null,
                pay.ConvertTo(den), interest, principalPart.ConvertTo(den), balance));
        }
        return new AmortizationSchedule(rows, totalPaid, totalInterest);
    }

    private static DateOnly PaymentDate(DateOnly first, int index, int perYear) => perYear switch
    {
        1 or 2 or 3 or 4 or 6 or 12 => first.AddMonths(index * (12 / perYear)),
        24 => first.AddMonths(index / 2).AddDays(index % 2 == 0 ? 0 : 15),
        26 => first.AddDays(14 * index),
        52 => first.AddDays(7 * index),
        _ => first.AddDays(index),
    };
}
