using System.Numerics;
using System.Text.Json;
using AccountingSoftware.Core;

namespace AccountingSoftware.Core.Tests;

public class RationalTests
{
    [Theory]
    // value num/den -> rounded to integer
    [InlineData(5, 2, RoundingMode.Floor, 2)]
    [InlineData(5, 2, RoundingMode.Ceiling, 3)]
    [InlineData(5, 2, RoundingMode.Truncate, 2)]
    [InlineData(5, 2, RoundingMode.Promote, 3)]
    [InlineData(5, 2, RoundingMode.HalfDown, 2)]
    [InlineData(5, 2, RoundingMode.HalfUp, 3)]
    [InlineData(5, 2, RoundingMode.Bankers, 2)]
    [InlineData(7, 2, RoundingMode.Bankers, 4)]
    [InlineData(-5, 2, RoundingMode.Floor, -3)]
    [InlineData(-5, 2, RoundingMode.Ceiling, -2)]
    [InlineData(-5, 2, RoundingMode.Truncate, -2)]
    [InlineData(-5, 2, RoundingMode.Promote, -3)]
    [InlineData(-5, 2, RoundingMode.HalfDown, -2)]
    [InlineData(-5, 2, RoundingMode.HalfUp, -3)]
    [InlineData(-5, 2, RoundingMode.Bankers, -2)]
    [InlineData(-7, 2, RoundingMode.Bankers, -4)]
    [InlineData(8, 3, RoundingMode.HalfDown, 3)]
    [InlineData(7, 3, RoundingMode.HalfUp, 2)]
    // truncated quotient is zero: the bump follows the sign of the true quotient
    [InlineData(1, 3, RoundingMode.Promote, 1)]
    [InlineData(-1, 3, RoundingMode.Promote, -1)]
    [InlineData(-1, 3, RoundingMode.Floor, -1)]
    [InlineData(-1, 3, RoundingMode.Ceiling, 0)]
    [InlineData(1, 3, RoundingMode.Floor, 0)]
    [InlineData(-2, 3, RoundingMode.HalfUp, -1)]
    [InlineData(1, 2, RoundingMode.Bankers, 0)]
    [InlineData(3, 2, RoundingMode.Bankers, 2)]
    public void ConvertTo_applies_rounding_mode(long num, long den, RoundingMode mode, long expected)
    {
        var r = new Rational(num, den).ConvertTo(1, mode);
        Assert.Equal(new BigInteger(expected), r.Numerator);
        Assert.Equal(BigInteger.One, r.Denominator);
    }

    [Fact]
    public void Never_mode_throws_on_remainder_but_passes_exact_values()
    {
        Fx.Throws(ErrorCode.Remainder, () => new Rational(1, 3).ConvertTo(100, RoundingMode.Never));
        Assert.Equal(new Rational(50, 100), new Rational(1, 2).ConvertTo(100, RoundingMode.Never));
        Assert.Equal(new BigInteger(100), new Rational(1, 2).ConvertTo(100, RoundingMode.Never).Denominator);
    }

    [Fact]
    public void Default_rounding_is_half_up_away_from_zero()
    {
        Assert.Equal(Fx.R(0.13m), Fx.R(0.125m).ConvertTo(100));
        Assert.Equal(Fx.R(-0.13m), Fx.R(-0.125m).ConvertTo(100));
        Assert.Equal(Fx.R(0.12m), Fx.R(0.1249m).ConvertTo(100));
    }

    [Fact]
    public void Denominator_policies()
    {
        var half = new Rational(1, 2); var third = new Rational(1, 3);
        var lcd = Rational.Add(half, third, policy: DenominatorPolicy.Lcd);
        Assert.Equal(new BigInteger(5), lcd.Numerator); Assert.Equal(new BigInteger(6), lcd.Denominator);

        var reduced = Rational.Add(new Rational(2, 4), new Rational(2, 4), policy: DenominatorPolicy.Reduce);
        Assert.Equal(BigInteger.One, reduced.Numerator); Assert.Equal(BigInteger.One, reduced.Denominator);

        var exact = Rational.Multiply(new Rational(2, 4), new Rational(2, 4));
        Assert.Equal(new BigInteger(16), exact.Denominator);

        var fixedSum = Rational.Add(new Rational(150, 100), new Rational(25, 100), policy: DenominatorPolicy.Fixed);
        Assert.Equal(new BigInteger(175), fixedSum.Numerator); Assert.Equal(new BigInteger(100), fixedSum.Denominator);
        Fx.Throws(ErrorCode.DenominatorMismatch, () => Rational.Add(half, third, policy: DenominatorPolicy.Fixed));

        var sig = Rational.Divide(1, 3, mode: RoundingMode.HalfUp, policy: DenominatorPolicy.SigFigs, sigFigs: 3);
        Assert.Equal(new BigInteger(333), sig.Numerator); Assert.Equal(new BigInteger(1000), sig.Denominator);
        var sigBig = Rational.Multiply(Fx.R(1234.5678m), 1, mode: RoundingMode.HalfUp, policy: DenominatorPolicy.SigFigs, sigFigs: 6);
        Assert.Equal(Fx.R(1234.57m), sigBig);
    }

    [Fact]
    public void Explicit_denominator_with_rounding()
    {
        var r = Rational.Divide(10, 3, 100, RoundingMode.HalfUp);
        Assert.Equal(Fx.R(3.33m), r);
        Assert.Equal(new BigInteger(100), r.Denominator);
        Fx.Throws(ErrorCode.Remainder, () => Rational.Divide(10, 3, 100));
    }

    [Fact]
    public void Division_by_zero_and_zero_denominator_are_errors()
    {
        Fx.Throws(ErrorCode.DivideByZero, () => Rational.Divide(1, 0));
        Fx.Throws(ErrorCode.DivideByZero, () => new Rational(1, 0));
        Fx.Throws(ErrorCode.DivideByZero, () => Rational.Zero.Invert());
    }

    [Fact]
    public void Decimal_fractions_do_not_drift()
    {
        Rational sum = Rational.Zero;
        for (int i = 0; i < 10; i++) sum += Fx.R(0.1m);
        Assert.Equal(Rational.One, sum);
        Assert.True((Fx.R(0.1m) + Fx.R(0.2m)) == Fx.R(0.3m));
    }

    [Fact]
    public void No_overflow_on_huge_intermediates()
    {
        var big = new Rational(long.MaxValue, 1);
        var product = big * big;
        Assert.Equal(BigInteger.Pow(long.MaxValue, 2), product.Numerator);
        Assert.Equal(big, product / big);
        Fx.Throws(ErrorCode.Overflow, () => product.NumeratorAsInt64());
    }

    [Fact]
    public void Equality_ordering_and_hash_are_by_value()
    {
        Assert.Equal(new Rational(1, 2), new Rational(2, 4));
        Assert.Equal(new Rational(1, 2).GetHashCode(), new Rational(50, 100).GetHashCode());
        Assert.True(new Rational(1, 3) < new Rational(1, 2));
        Assert.True(new Rational(-1, 2) < new Rational(-1, 3));
        Assert.Equal(new Rational(1, -2), new Rational(-1, 2));
        Assert.True(default(Rational).IsZero);
        Assert.Equal(BigInteger.One, default(Rational).Denominator);
        Assert.True(Rational.Same(Fx.R(1.004m), Fx.R(1.0m), 100));
        Assert.False(Rational.Same(Fx.R(1.005m), Fx.R(1.0m), 100));
    }

    [Theory]
    [InlineData("12.34", 1234, 100)]
    [InlineData("-5/10", -5, 10)]
    [InlineData("42", 42, 1)]
    [InlineData("-0.5", -5, 10)]
    [InlineData(".25", 25, 100)]
    [InlineData(" 7 / 8 ", 7, 8)]
    public void Parse_accepts_fractions_and_decimals(string text, long num, long den)
    {
        var r = Rational.Parse(text);
        Assert.Equal(new BigInteger(num), r.Numerator);
        Assert.Equal(new BigInteger(den), r.Denominator);
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("1/0")]
    [InlineData("")]
    [InlineData("1.2.3")]
    [InlineData("-")]
    public void Parse_rejects_garbage(string text)
    {
        Assert.False(Rational.TryParse(text, out _));
        Fx.Throws(ErrorCode.InvalidArgument, () => Rational.Parse(text));
    }

    [Fact]
    public void Conversions()
    {
        Rational fromDecimal = 12.340m;
        Assert.Equal(new BigInteger(12340), fromDecimal.Numerator);
        Assert.Equal(new BigInteger(1000), fromDecimal.Denominator);
        Assert.Equal(12.34m, fromDecimal.ToDecimal());
        Assert.Equal(-79228162514264337593543950335m, Rational.FromDecimal(decimal.MinValue).ToDecimal());
        Assert.True(new Rational(1, 4).TryToDecimal(2, out var d) && d == 0.25m);
        Assert.False(new Rational(1, 3).TryToDecimal(6, out _));
        Assert.Equal(0.3333333333333333333333333333m, new Rational(1, 3).ToDecimal());
        Assert.Equal(0.5, new Rational(1, 2).ToDouble());
        Assert.Equal(Fx.R(0.10m), Rational.FromDouble(0.1, 100));
        Assert.Equal("-1/3", new Rational(-1, 3).ToString());
        Assert.Equal("5", new Rational(5).ToString());
        Assert.Equal("-0.33", new Rational(-1, 3).ToDecimalString(2));
        Assert.Equal("12.50", Fx.R(12.5m).ToDecimalString(2));
        Assert.Equal("3", Fx.R(2.5m).ToDecimalString(0));
        Assert.Equal("1,234.50", Fx.R(1234.5m).ToString("N2", null));
        Assert.Equal(new Rational(2, 1), new Rational(1, 2).Invert());
        Assert.Equal(new Rational(1, 2), new Rational(-1, 2).Abs());
        var reduced = new Rational(50, 100).Reduce();
        Assert.Equal(new BigInteger(2), reduced.Denominator);
    }

    [Fact]
    public void Json_round_trips_as_fraction_string()
    {
        var json = JsonSerializer.Serialize(new Rational(1234, 100));
        Assert.Equal("\"1234/100\"", json);
        var back = JsonSerializer.Deserialize<Rational>(json);
        Assert.Equal(new BigInteger(1234), back.Numerator);
        Assert.Equal(new BigInteger(100), back.Denominator);
        Assert.Equal(Fx.R(1.5m), JsonSerializer.Deserialize<Rational>("1.5"));
    }
}
